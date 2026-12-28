using System;
using System.Collections.ObjectModel;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using LegendaryExplorer.Dialogs;
using LegendaryExplorer.Misc;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorer.Tools.LevelEditor;
using LegendaryExplorer.Tools.LevelEditor.Scene3D;
using LegendaryExplorer.Tools.PackageEditor;
using LegendaryExplorer.Tools.PackageEditor.Experiments;
using LegendaryExplorer.Tools.InterpEditor;
using LegendaryExplorer.Tools.FaceFXEditor.AutoFaceFXGenerator;
using LegendaryExplorer.UserControls.Interfaces;
using LegendaryExplorer.UserControls.SharedToolControls;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Dialogue;
using LegendaryExplorerCore.Kismet;
using LegendaryExplorerCore.Matinee;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.SharpDX;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.Animation;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.ObjectInfo;
using Newtonsoft.Json;
using System.Windows.Threading;
using CameraOrigin = LegendaryExplorer.Tools.InterpEditor.CameraOrigin;
using InterpTrackMoveTransform = LegendaryExplorer.Tools.InterpEditor.InterpTrackMoveTransform;
using StageBoneOriginResolver = LegendaryExplorer.Tools.InterpEditor.StageBoneOriginResolver;
using StageCameraDefinition = LegendaryExplorer.Tools.InterpEditor.StageCameraDefinition;
using StageConversationContext = LegendaryExplorer.Tools.InterpEditor.StageConversationContext;
using MessageBox = LegendaryExplorer.SharedUI.ThemedMessageBox;
using InterpCurveFloat = LegendaryExplorerCore.Unreal.BinaryConverters.InterpCurve<float>;
using Key = System.Windows.Input.Key;

namespace LegendaryExplorer.UserControls.ExportLoaderControls;

public sealed partial class CurveEditor3D : ExportLoaderControl, IActorEditorContext, ISceneRenderContextConfigurable,
    IWeakPackageUser
{
    private enum DialoguePreviewAudioGender
    {
        Male,
        Female
    }

    public enum DialoguePreviewPlayerGender
    {
        Female,
        Male
    }

    public sealed record DialogueNodePreviewActor(string ActorTag, CameraOrigin Origin,
        IReadOnlyList<string> Aliases = null);
    internal sealed record DialoguePreviewActorIdentity(string ActorTag, IReadOnlyList<string> Aliases);
    public sealed record DialoguePreviewHenchmanSlot(string SlotTag, string Description);
    public sealed record DialoguePreviewRecentLevelSet(string DisplayName, IReadOnlyList<string> FilePaths);
    public sealed record DialoguePreviewPlayerSelection(
        DialoguePreviewPlayerGender Gender,
        string AssetName,
        bool UseFemaleLines,
        string BodyModelName,
        string HeadModelName,
        string HairModelName)
    {
        public static DialoguePreviewPlayerSelection Female { get; } = new(
            DialoguePreviewPlayerGender.Female,
            "SFX_HumanFemale_FaceFX",
            true,
            "HMF_ARM_CTHb_MDL",
            "HMF_HED_PROShepard_MDL",
            "HMF_HIR_PROShepard_MDL");

        public static DialoguePreviewPlayerSelection Male { get; } = new(
            DialoguePreviewPlayerGender.Male,
            "SFX_HumanMale_FaceFX",
            false,
            "HMM_ARM_CTHb_MDL",
            "HMM_HED_PROSheppard_MDL",
            null);

        public static DialoguePreviewPlayerSelection ForGender(DialoguePreviewPlayerGender gender) =>
            gender == DialoguePreviewPlayerGender.Male ? Male : Female;
    }
    public sealed record DialogueNodeReference(bool IsReply, int Index);

    private sealed record DialogueNodePreviewConfiguration(
        ConversationExtended Conversation,
        DialogueNodeExtended Node,
        IReadOnlyList<DialogueNodePreviewActor> Actors,
        IReadOnlyList<string> LevelPaths,
        StageConversationContext StageContext,
        DialoguePreviewPlayerSelection PlayerSelection,
        IReadOnlyDictionary<string, string> HenchmanAssignments,
        DialogueCachePreset CachePreset,
        string NewCacheLabel,
        float VoStartTime);

    public sealed class DialogueTimelineSegment : NotifyPropertyChangedBase
    {
        private float startTime;
        private bool isOnActivePath;
        private bool isVisited;
        private bool isAwaitingBranchChoice;
        private bool isAwaitingSceneShopChoice;
        private bool isAvailableBranch;
        private IReadOnlyList<DialogueBranchOption> branchOptions = [];

        public DialogueNodeExtended Node { get; init; }
        public DialogueNodeReference Reference { get; init; }
        public float StartTime
        {
            get => startTime;
            set
            {
                if (SetProperty(ref startTime, value))
                {
                    OnPropertyChanged(nameof(EndTime));
                }
            }
        }
        public float Duration { get; init; }
        public float EndTime => StartTime + Duration;
        public string NodeLabel => $"{(Node.IsReply ? "R" : "E")}{Node.NodeCount}";
        public string LineLabel => string.IsNullOrWhiteSpace(Node.Line) ? $"StrRef {Node.LineStrRef}" : Node.Line;
        public string DisplayLabel => $"{NodeLabel}  {LineLabel}";
        public string SpeakerLabel => Node.SpeakerTag?.SpeakerName ?? "None";
        public string ListenerLabel { get; init; }
        public string StrRefLabel => Node.LineStrRef > 0 ? Node.LineStrRef.ToString(CultureInfo.InvariantCulture) : "No TLK";
        public string DurationLabel => $"{Duration:0.00}s";
        public IReadOnlyList<DialogueBranchOption> BranchOptions
        {
            get => branchOptions;
            set
            {
                if (SetProperty(ref branchOptions, value ?? []))
                {
                    OnPropertyChanged(nameof(HasBranches));
                }
            }
        }
        public bool HasBranches => BranchOptions.Count > 1;
        public DialogueTimelineSegment Parent { get; set; }
        public DialogueBranchOption IncomingBranch { get; set; }
        public int TreeDepth { get; set; }
        public double TreeLeft { get; set; }
        public double TreeTop { get; set; }
        public bool IsOnActivePath
        {
            get => isOnActivePath;
            set => SetProperty(ref isOnActivePath, value);
        }
        public bool IsVisited
        {
            get => isVisited;
            set => SetProperty(ref isVisited, value);
        }
        public bool IsAwaitingBranchChoice
        {
            get => isAwaitingBranchChoice;
            set => SetProperty(ref isAwaitingBranchChoice, value);
        }
        public bool IsAwaitingSceneShopChoice
        {
            get => isAwaitingSceneShopChoice;
            set => SetProperty(ref isAwaitingSceneShopChoice, value);
        }
        public bool IsAvailableBranch
        {
            get => isAvailableBranch;
            set => SetProperty(ref isAvailableBranch, value);
        }
    }

    private sealed class DialogueSegmentRuntime
    {
        public DialogueTimelineSegment Segment { get; init; }
        public TrackMovePlaybackOption PrimaryTrackMove { get; init; }
        public IReadOnlyList<TrackMovePlaybackOption> TrackMoves { get; init; } = [];
        public IReadOnlyList<TrackMovePlaybackOption> ExtraTrackMoves { get; init; } = [];
        public IReadOnlyList<DirectorPlaybackOption> DirectorTracks { get; init; } = [];
        public IReadOnlyList<TrackMovePlaybackOption> CameraTracks { get; init; } = [];
        public IReadOnlyList<GestureTrackOption> GestureTracks { get; init; } = [];
        public Dictionary<string, TrackMovePlaybackOption> ActorTrackAssignments { get; init; }
            = new Dictionary<string, TrackMovePlaybackOption>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, GestureTrackOption> ActorGestureAssignments { get; init; }
            = new Dictionary<string, GestureTrackOption>(StringComparer.OrdinalIgnoreCase);
        public IReadOnlyList<ActorDirectionTrack> DirectionTracks { get; init; } = [];
        public IReadOnlyList<FaceOnlyVoEvent> FaceOnlyVoEvents { get; init; } = [];
        public ExportEntry DialogueAudio { get; init; }
        public DialogueFaceFxBinding MainFaceFx { get; init; }
        public IReadOnlyDictionary<FaceOnlyVoEvent, DialogueFaceFxBinding> FaceOnlyVoFaceFx { get; init; }
            = new Dictionary<FaceOnlyVoEvent, DialogueFaceFxBinding>();
        public Dictionary<string, CameraOrigin> StartActorOrigins { get; } =
            new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, CameraOrigin> EndActorOrigins { get; } =
            new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, CameraOrigin> ActorOriginOverrides { get; } =
            new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, float> ActorRootMotionYawOffsets { get; } =
            new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, float> ActorRootMotionFacingYawOffsets { get; } =
            new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> AlignedPlayerRootMotionActors { get; } =
            new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> StartLookAtTargets { get; } =
            new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> EndLookAtTargets { get; } =
            new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, CameraOrigin> StartCameraOrigins { get; } =
            new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, CameraOrigin> EndCameraOrigins { get; } =
            new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, float> StartCameraFovs { get; } =
            new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, float> EndCameraFovs { get; } =
            new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, Matrix4x4[]> StartActorGesturePoses { get; } =
            new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, Matrix4x4[]> EndActorGesturePoses { get; } =
            new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, DialogueGesturePoseState> StartActorGestureStates { get; } =
            new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, DialogueGesturePoseState> EndActorGestureStates { get; } =
            new(StringComparer.OrdinalIgnoreCase);
        public IReadOnlyList<DialoguePreviewTracks.LightingTrack> LightingTracks { get; set; } = [];
        public IReadOnlyList<DialoguePreviewTracks.VisibilityTrack> VisibilityTracks { get; set; } = [];
        public IReadOnlyList<DialoguePreviewTracks.SwitchCameraTrackData> SwitchCameraTracks { get; set; } = [];
        public IReadOnlyDictionary<string, DialoguePreviewTracks.AnimControlTrackData> CameraBoomTracks { get; set; } =
            new Dictionary<string, DialoguePreviewTracks.AnimControlTrackData>(StringComparer.OrdinalIgnoreCase);
        public IReadOnlyList<float> DirectorCutTimes { get; set; } = [];
        public bool HasPendingPreviewChanges { get; set; }
        public bool HasPendingPackageChanges { get; set; }

        public bool HasPendingChanges => HasPendingPreviewChanges
                                         || HasPendingPackageChanges
                                         || TrackMoves.Any(option => option.Model?.HasPendingChanges == true)
                                         || TrackMoves.Select(option => option.FovModel).Where(model => model is not null)
                                             .Distinct().Any(model => model.HasPendingChanges);
    }

    private sealed record DialogueRuntimeEditState(
        bool HasPendingPreviewChanges,
        bool HasPendingPackageChanges,
        bool HadPendingCurveChanges,
        IReadOnlyDictionary<string, CameraOrigin> ActorOriginOverrides,
        IReadOnlyDictionary<string, (int TrackUIndex, int GroupUIndex)> ActorTrackAssignments,
        IReadOnlyDictionary<string, (int TrackUIndex, int GroupUIndex)> ActorGestureAssignments);

    private sealed record DialogueWorkingMemoryRuntimeKey(DialogueNodeReference Node, string VariantKey);

    private sealed record DialogueWorkingMemoryRuntimeSnapshot(
        bool HasPendingPreviewChanges,
        bool HasPendingPackageChanges,
        IReadOnlyDictionary<string, CameraOrigin> ActorOriginOverrides,
        IReadOnlyDictionary<string, (int TrackUIndex, int GroupUIndex)> ActorTrackAssignments,
        IReadOnlyDictionary<string, (int TrackUIndex, int GroupUIndex)> ActorGestureAssignments,
        IReadOnlyDictionary<int, CurveEditor3DModelSnapshot> TrackModels,
        IReadOnlyDictionary<int, CurveEditor3DFovModelSnapshot> FovModels);

    private sealed record DialogueWorkingMemorySnapshot(
        byte[] PackageData,
        long PackageRevision,
        IReadOnlyDictionary<DialogueWorkingMemoryRuntimeKey, DialogueWorkingMemoryRuntimeSnapshot> Runtimes,
        IReadOnlyDictionary<DialogueNodeReference, IReadOnlySet<int>> PendingNodeRefreshes,
        IReadOnlySet<DialogueNodeReference> AffectedNodes,
        IReadOnlySet<int> PendingImportHeaders,
        IReadOnlySet<int> PendingExportHeaders,
        IReadOnlySet<int> PendingExportData);

    private sealed record DialogueGesturePoseState(ExportEntry Animation, float AnimationTime);

    public sealed class DialogueBranchOption : NotifyPropertyChangedBase
    {
        private bool isSelected;

        public DialogueNodeExtended Source { get; init; }
        public DialogueNodeExtended Target { get; init; }
        public DialogueNodeReference TargetReference { get; init; }
        public string BranchKey { get; init; }
        public string Category { get; init; }
        public bool IsSelected
        {
            get => isSelected;
            set => SetProperty(ref isSelected, value);
        }
        public DialogueTimelineSegment SourceSegment { get; set; }
        public DialogueTimelineSegment TargetSegment { get; set; }
        public string NodeLabel => $"{(Target.IsReply ? "R" : "E")}{Target.NodeCount}";
        public string LineLabel => string.IsNullOrWhiteSpace(Target.Line) ? $"StrRef {Target.LineStrRef}" : Target.Line;
        public string DisplayLabel => string.IsNullOrWhiteSpace(Category)
            ? $"{NodeLabel}: {LineLabel}"
            : $"{Category} — {NodeLabel}: {LineLabel}";
    }

    public sealed class DialogueTimelineEdge : NotifyPropertyChangedBase
    {
        private bool isOnActivePath;

        public DialogueTimelineSegment Source { get; init; }
        public DialogueTimelineSegment Target { get; init; }
        public DialogueBranchOption Branch { get; init; }
        public double X1 => Source.TreeLeft + 230;
        public double Y1 => Source.TreeTop + 41;
        public double X2 => Target.TreeLeft;
        public double Y2 => Target.TreeTop + 41;
        public bool IsOnActivePath
        {
            get => isOnActivePath;
            set => SetProperty(ref isOnActivePath, value);
        }
    }

    private sealed class PreviewActorWidgetTarget : ITransformWidgetTarget
    {
        private Vector3 location;
        private Rotator rotation;

        public Action<CameraOrigin> TransformChanged { get; set; }
        public Vector3 Location
        {
            get => location;
            set
            {
                location = value;
                NotifyTransformChanged();
            }
        }

        public Rotator Rotation
        {
            get => rotation;
            set
            {
                rotation = value;
                NotifyTransformChanged();
            }
        }

        public float DrawScale { get; set; } = 1;
        public Vector3 DrawScale3D { get; set; } = Vector3.One;
        public bool IsReadOnly => false;
        public Matrix4x4 LocalToWorld => ActorUtils.ComposeLocalToWorld(Location, Rotation, Vector3.One);
        public TransformSnapshot SnapshotTransform() => new(Location, Rotation, DrawScale, DrawScale3D);

        public void SetTransform(CameraOrigin origin)
        {
            location = origin.Location;
            rotation = Rotator.FromDegreesVector(origin.Rotation);
        }

        private void NotifyTransformChanged()
        {
            TransformChanged?.Invoke(new CameraOrigin(location, rotation.GetDegreesVector()));
        }
    }

    private sealed record ActorDirectionKey(
        float Time,
        bool Enabled,
        string TargetActorTag,
        string TargetStageNode,
        float OrientationOffset);

    private sealed record ActorDirectionTrack(
        PreviewActorConfiguration Actor,
        bool IsLookAt,
        IReadOnlyList<ActorDirectionKey> Keys);

    private sealed record FaceOnlyVoEvent(
        float StartTime,
        ExportEntry Track,
        ExportEntry Group,
        DialogueNodeExtended Node,
        PreviewActorConfiguration Actor);

    private sealed record DialogueFaceFxBinding(
        PreviewActorConfiguration Actor,
        FaceFXAsset Asset,
        FaceFXAnimSet AnimSet,
        FaceFXLine Line,
        float TimelineOffset);

    private sealed record TaggedDialoguePreviewActor(ExportEntry Actor, TagUsage Usage);

    private sealed class ActorModelSet : IDisposable
    {
        public sealed class Component : IDisposable
        {
            public PreviewActorModelComponent Kind { get; init; }
            public ModelPreview<LEVertex> Model { get; init; }
            public SkinnedMeshRenderer Renderer { get; init; }
            public Matrix4x4? LocalTransform { get; init; }
            public void Dispose()
            {
                // Release the UAV before its model disposes the vertex buffer it references.
                Renderer?.Dispose();
                Model?.Dispose();
            }
        }

        private readonly Dictionary<string, Component> components = new(StringComparer.OrdinalIgnoreCase);
        public ModelPreview<LEVertex> Body => components.Values
            .FirstOrDefault(component => component.Kind == PreviewActorModelComponent.Body)?.Model;
        public IReadOnlyCollection<Component> Components => components.Values;

        public void Set(PreviewActorModelComponent component, ModelPreview<LEVertex> model,
            SkinnedMeshRenderer renderer, string slotName = null, Matrix4x4? localTransform = null)
        {
            string key = string.IsNullOrWhiteSpace(slotName) ? component.ToString() : slotName;
            if (components.Remove(key, out Component previous)) previous.Dispose();
            components[key] = new Component
            {
                Kind = component,
                Model = model,
                Renderer = renderer,
                LocalTransform = localTransform,
            };
        }

        public void Remove(PreviewActorModelComponent component)
        {
            foreach (string key in components.Where(pair => pair.Value.Kind == component)
                         .Select(pair => pair.Key).ToArray())
            {
                if (components.Remove(key, out Component previous)) previous.Dispose();
            }
        }

        public void Dispose()
        {
            foreach (Component component in components.Values) component.Dispose();
            components.Clear();
        }
    }

    private sealed class GestureTrackOption
    {
        public static readonly GestureTrackOption None = new() { DisplayName = "None" };

        public string DisplayName { get; init; }
        public ExportEntry Group { get; init; }
        public ExportEntry Track { get; init; }
        public IReadOnlyList<GesturePreviewExportLoader.GestureAnimationItem> Animations { get; init; } = [];
        public GesturePreviewExportLoader.GestureAnimationItem StartingPose { get; init; }
        public IReadOnlyList<AnimationPreviewControl.AnimationTimelineClip> Timeline { get; init; } = [];
        public string Status { get; init; }
        public bool HasResolvedTimeline => Timeline.Count > 0;
    }

    internal static (float Start, float End) ResolveStartingPoseTimelineRange(
        IReadOnlyList<AnimationPreviewControl.AnimationTimelineClip> timelineClips,
        float? playbackDuration, float animationStart, float animationSequenceLength)
    {
        float start = timelineClips.Count > 0
            ? Math.Min(0, timelineClips.Min(clip => clip.StartTime))
            : 0;
        float end = playbackDuration is > 0
            ? playbackDuration.Value
            : timelineClips.Count > 0
                ? timelineClips.Max(clip => clip.EndTime)
                : start + Math.Max(0, animationSequenceLength - animationStart);
        return (start, end);
    }

    private sealed class PreviewActorAnimationState
    {
        public sealed class LayeredAnimationPlayer : AnimPlayer
        {
            private Matrix4x4[] heldGestureComponentPose;
            private readonly int lookAtBoneIndex;
            private readonly Matrix4x4[] bindLocalTransforms;
            private bool poseDirty = true;

            public AnimSequencePlayer GesturePlayer { get; }
            public FaceFxPlayer FaceFxPlayer { get; }
            public Vector3? LookAtTargetComponent { get; private set; }
            public bool HasLayeredAnimation => GesturePlayer.HasAnimation
                                               || heldGestureComponentPose is not null
                                               || FaceFxPlayer.HasAnimation;
            public bool HasLookAtTarget => lookAtBoneIndex >= 0 && LookAtTargetComponent.HasValue;
            public float GestureTimelineOffset { get; set; }
            public bool LoopStandaloneGesture { get; set; }
            public bool HoldGesturePose { get; set; }
            public float FaceFxTimelineOffset { get; set; }
            public override bool HasAnimation => HasLayeredAnimation || HasLookAtTarget;
            public override float Duration => Math.Max(GesturePlayer.Duration, FaceFxPlayer.Duration);
            public override float StartTime => Math.Min(GesturePlayer.StartTime, FaceFxTimelineOffset);
            public override float EndTime => Math.Max(GesturePlayer.EndTime, FaceFxTimelineOffset + FaceFxPlayer.Duration);

            public LayeredAnimationPlayer(SkeletalMesh skeletalMesh) : base(skeletalMesh)
            {
                GesturePlayer = new AnimSequencePlayer(skeletalMesh);
                FaceFxPlayer = new FaceFxPlayer(skeletalMesh);
                lookAtBoneIndex = FindLookAtBoneIndex(_bones);
                bindLocalTransforms = new Matrix4x4[_bones.Length];
                for (int i = 0; i < _bones.Length; i++)
                {
                    MeshBone bone = _bones[i];
                    bindLocalTransforms[i] = Matrix4x4.CreateFromQuaternion(bone.Orientation)
                                             * Matrix4x4.CreateTranslation(bone.Position);
                }
            }

            public override void SetCurrentTime(float time)
            {
                poseDirty = true;
                CurrentTime = time;
                if (!HoldGesturePose)
                {
                    float gestureTime = time + GestureTimelineOffset;
                    if (LoopStandaloneGesture && GesturePlayer.Duration > 0)
                    {
                        gestureTime %= GesturePlayer.Duration;
                    }
                    GesturePlayer.SetCurrentTime(gestureTime);
                }
                FaceFxPlayer.SetCurrentTime(FaceFxPlayer.StartTime + time - FaceFxTimelineOffset);
            }

            public override Matrix4x4[] ComputeSkinningMatrices()
            {
                if (!poseDirty)
                {
                    return _skinningMatrices;
                }

                bool hasGesture = GesturePlayer.HasAnimation;
                bool hasHeldGesture = !hasGesture && heldGestureComponentPose is not null;
                bool hasFaceFx = FaceFxPlayer.HasAnimation;
                if (hasGesture)
                {
                    GesturePlayer.ComputeSkinningMatrices();
                }
                if (hasFaceFx)
                {
                    FaceFxPlayer.ComputeSkinningMatrices();
                }

                for (int index = 0; index < _skinningMatrices.Length; index++)
                {
                    MeshBone bone = _bones[index];
                    Matrix4x4 bodyLocal = hasGesture
                        ? GetLocalTransform(GesturePlayer.BoneComponentSpaceTransforms, index)
                        : hasHeldGesture
                            ? GetLocalTransform(heldGestureComponentPose, index)
                            : bindLocalTransforms[index];
                    Matrix4x4 finalLocal = bodyLocal;
                    if (hasFaceFx)
                    {
                        Matrix4x4 faceRefLocal = FaceFxPlayer.GetReferenceLocalTransform(index);
                        Matrix4x4 faceLocal = GetLocalTransform(FaceFxPlayer.BoneComponentSpaceTransforms, index);
                        if (faceLocal != faceRefLocal)
                        {
                            finalLocal = ComposeDialogueFaceFxLocal(finalLocal, faceRefLocal, faceLocal);
                        }
                    }

                    Matrix4x4 componentTransform = bone.ParentIndex >= 0 && bone.ParentIndex < index
                        ? finalLocal * _boneComponentSpace[bone.ParentIndex]
                        : finalLocal;
                    if (index == lookAtBoneIndex && LookAtTargetComponent is { } lookAtTarget)
                    {
                        componentTransform = ApplyLookAtBoneRotation(componentTransform, lookAtTarget);
                    }
                    _boneComponentSpace[index] = componentTransform;
                    _skinningMatrices[index] = _inverseBindPose[index] * _boneComponentSpace[index];
                }
                poseDirty = false;
                return _skinningMatrices;
            }

            public void SetLookAtTargetComponent(Vector3? target)
            {
                if (LookAtTargetComponent == target)
                {
                    return;
                }
                LookAtTargetComponent = target;
                poseDirty = true;
            }

            public void InvalidatePose() => poseDirty = true;

            public Vector3? GetLookAtAnchorComponent()
            {
                if (lookAtBoneIndex < 0)
                {
                    return null;
                }
                ComputeSkinningMatrices();
                return _boneComponentSpace[lookAtBoneIndex].Translation;
            }

            private static int FindLookAtBoneIndex(IReadOnlyList<MeshBone> bones)
            {
                string[] preferredNames = ["Head", "Bip01_Head", "b_head"];
                foreach (string preferredName in preferredNames)
                {
                    for (int index = 0; index < bones.Count; index++)
                    {
                        if (bones[index].Name.Instanced.Equals(preferredName, StringComparison.OrdinalIgnoreCase))
                        {
                            return index;
                        }
                    }
                }
                for (int index = 0; index < bones.Count; index++)
                {
                    if (bones[index].Name.Instanced.Contains("head", StringComparison.OrdinalIgnoreCase))
                    {
                        return index;
                    }
                }
                return -1;
            }

            public Matrix4x4[] CaptureGesturePose()
            {
                if (GesturePlayer.HasAnimation)
                {
                    GesturePlayer.ComputeSkinningMatrices();
                    return (Matrix4x4[])GesturePlayer.BoneComponentSpaceTransforms.Clone();
                }
                return heldGestureComponentPose is null
                    ? null
                    : (Matrix4x4[])heldGestureComponentPose.Clone();
            }

            public void SetHeldGesturePose(Matrix4x4[] componentPose)
            {
                GesturePlayer.SetAnimation(null);
                heldGestureComponentPose = componentPose is null || componentPose.Length != _bones.Length
                    ? null
                    : (Matrix4x4[])componentPose.Clone();
                HoldGesturePose = heldGestureComponentPose is not null;
                poseDirty = true;
            }

            public void ClearHeldGesturePose()
            {
                heldGestureComponentPose = null;
                poseDirty = true;
            }

            private Matrix4x4 GetLocalTransform(Matrix4x4[] componentPose, int boneIndex)
            {
                int parentIndex = _bones[boneIndex].ParentIndex;
                if (parentIndex >= 0 && parentIndex < boneIndex
                    && Matrix4x4.Invert(componentPose[parentIndex], out Matrix4x4 inverseParent))
                {
                    return componentPose[boneIndex] * inverseParent;
                }
                return componentPose[boneIndex];
            }
        }

        public SkeletalMesh SkeletalMesh { get; init; }
        public SkinnedMeshRenderer Renderer { get; init; }
        public LayeredAnimationPlayer Player { get; init; }
        public GestureTrackOption AppliedGesture { get; private set; }
        public bool HasTimeline => Player?.HasLayeredAnimation == true;
        public bool HasGestureTimeline => Player?.GesturePlayer?.HasAnimation == true;
        public bool HasLookAtTarget => Player?.HasLookAtTarget == true;

        public Vector3 EvaluateExtractedRootMotion(float time)
        {
            SetTime(time);
            return Player.GesturePlayer.EvaluateExtractedRootMotionTranslation(time);
        }

        public Vector3 EvaluateExtractedRootMotionDelta(float startTime, float endTime)
        {
            if (endTime <= startTime)
            {
                // The TrackMove still owns translation, but the gesture pose must continue to
                // evaluate while the actor traverses the spline.
                EvaluateExtractedRootMotion(endTime);
                return Vector3.Zero;
            }

            SetTime(endTime);
            Vector3 start = Player.GesturePlayer.EvaluateExtractedRootMotionTranslation(startTime);
            Vector3 end = Player.GesturePlayer.EvaluateExtractedRootMotionTranslation(endTime);
            return end - start;
        }

        public void SetTimeline(GesturePreviewExportLoader.GestureAnimationItem startingPose,
            IEnumerable<AnimationPreviewControl.AnimationTimelineClip> timeline, PackageCache packageCache,
            float? playbackDuration = null, GestureTrackOption gesture = null,
            bool maskDialogueOverlayStaticBones = false, bool extractRootTranslation = false,
            float? startingPoseTimeOverride = null, Func<ExportEntry, AnimSequence> animResolver = null)
        {
            AppliedGesture = gesture;
            List<AnimationPreviewControl.AnimationTimelineClip> timelineClips = timeline.ToList();
            Player.ClearHeldGesturePose();
            Player.GesturePlayer.SetAnimation(null);
            Player.GestureTimelineOffset = 0;
            Player.LoopStandaloneGesture = false;
            Player.HoldGesturePose = false;
            AnimSequence ResolveAnim(ExportEntry export)
            {
                if (animResolver is not null)
                {
                    return animResolver(export);
                }
                AnimSequence seq = ObjectBinary.From<AnimSequence>(export);
                seq.DecompressAnimationData();
                return seq;
            }
            AnimSequence startingPoseAnimation = null;
            if (startingPose?.AnimationExport is not null)
            {
                startingPoseAnimation = ResolveAnim(startingPose.AnimationExport);
                float startingPoseTime = Math.Clamp(startingPoseTimeOverride ?? startingPose.Settings.StartOffset,
                    0, startingPoseAnimation.SequenceLength);
                Player.GesturePlayer.SetAnimation(startingPoseAnimation, packageCache);
                Player.GesturePlayer.SetCurrentTime(startingPoseTime);
                Player.GesturePlayer.ComputeSkinningMatrices();
                if (timelineClips.Count == 0 && !maskDialogueOverlayStaticBones)
                {
                    Player.GestureTimelineOffset = startingPoseTime;
                    Player.LoopStandaloneGesture = true;
                }
            }
            List<AnimSequencePlayer.ScheduledAnimationClip> scheduledClips = [];
            if (startingPoseAnimation is not null
                && (timelineClips.Count > 0 || maskDialogueOverlayStaticBones))
            {
                float animationStart = Math.Clamp(startingPoseTimeOverride ?? startingPose.Settings.StartOffset,
                    0, startingPoseAnimation.SequenceLength);
                (float baseStart, float baseEnd) = ResolveStartingPoseTimelineRange(timelineClips,
                    playbackDuration, animationStart, startingPoseAnimation.SequenceLength);
                if (baseEnd > baseStart && startingPoseAnimation.SequenceLength > animationStart)
                {
                    scheduledClips.Add(new AnimSequencePlayer.ScheduledAnimationClip
                    {
                        Animation = startingPoseAnimation,
                        StartTime = baseStart,
                        EndTime = baseEnd,
                        AnimationStartTime = animationStart,
                        AnimationEndTime = startingPoseAnimation.SequenceLength,
                        Weight = 1,
                        Loop = true,
                        IsBaseLayer = true,
                        NormalizeRootTranslation = extractRootTranslation,
                    });
                }
            }
            // A starting-pose reference can resolve without producing a usable base clip (for
            // example when its inherited continuation time is at the sequence end). In that case,
            // hold the first authored full-body pose until its key so the actor never falls back to
            // the skeletal bind pose during the node's pre-roll.
            bool hasBasePoseAtTimelineStart = scheduledClips.Any(clip => clip.IsBaseLayer
                                                                         && clip.StartTime <= 0
                                                                         && clip.EndTime > 0);
            AnimationPreviewControl.AnimationTimelineClip preRollClip = !hasBasePoseAtTimelineStart
                ? timelineClips.Where(clip => clip.AnimationExport is not null && clip.StartTime > 0)
                    .OrderByDescending(clip => clip.IsBaseLayer)
                    .ThenBy(clip => clip.StartTime)
                    .FirstOrDefault()
                : null;
            foreach (AnimationPreviewControl.AnimationTimelineClip clip in timelineClips)
            {
                if (clip.AnimationExport is null)
                {
                    continue;
                }

                AnimSequence animation = ResolveAnim(clip.AnimationExport);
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
                    HoldBeforeStart = ReferenceEquals(clip, preRollClip) && clip.StartTime > 0,
                    // Matinee locomotion is supplied by the TrackGesture starting pose while
                    // BioGestureData entries layer head/body gestures over it. Head gestures still
                    // contain constant tracks for the rest of the skeleton; treating those as a
                    // full-body overlay replaces the walk cycle and makes the actor slide. Apply
                    // the motion mask only in whole-conversation playback so the standalone
                    // Gesture Preview and regular 3D editor continue showing complete clips.
                    // Transition clips are full-body bridges into a new pose. Masking their
                    // constant tracks lets the destination pose leak through while the bridge is
                    // still playing, so only ordinary gesture overlays receive the motion mask.
                    UseMotionBoneMask = clip.UseMotionBoneMask
                                        || maskDialogueOverlayStaticBones
                                        && !clip.IsBaseLayer
                                        && !clip.IsTransition,
                    NormalizeRootTranslation = extractRootTranslation,
                });
            }

            if (scheduledClips.Count > 0)
            {
                Player.GesturePlayer.SetAnimationTimeline(scheduledClips, packageCache);
            }
            Player.InvalidatePose();
            Renderer.NeedsUpdate = true;
        }

        public void SetFaceFx(FaceFXAsset asset, FaceFXAnimSet animSet, FaceFXLine line, float timelineOffset)
        {
            Player.FaceFxPlayer.FxActor = asset;
            Player.FaceFxPlayer.AnimSet = animSet;
            Player.FaceFxPlayer.SetFaceFXLine(line);
            Player.FaceFxTimelineOffset = timelineOffset;
            Player.InvalidatePose();
            Renderer.NeedsUpdate = true;
        }

        public void AttachFaceFx(FaceFXAsset asset)
        {
            Player.FaceFxPlayer.SetFaceFXLine(null);
            Player.FaceFxPlayer.AnimSet = null;
            Player.FaceFxPlayer.FxActor = asset;
            Player.FaceFxTimelineOffset = 0;
            Player.InvalidatePose();
            Renderer.NeedsUpdate = true;
        }

        public void ClearFaceFx()
        {
            Player.FaceFxPlayer.SetFaceFXLine(null);
            Player.FaceFxPlayer.AnimSet = null;
            Player.FaceFxPlayer.FxActor = null;
            Player.FaceFxTimelineOffset = 0;
            Player.InvalidatePose();
            Renderer.NeedsUpdate = true;
        }

        public void SetTime(float time)
        {
            Player.SetCurrentTime(time);
            Renderer.NeedsUpdate = true;
        }

        public void Clear()
        {
            AppliedGesture = null;
            Player.GesturePlayer.SetAnimation(null);
            Player.ClearHeldGesturePose();
            Player.GestureTimelineOffset = 0;
            Player.LoopStandaloneGesture = false;
            Player.HoldGesturePose = false;
            Player.SetLookAtTargetComponent(null);
            Player.InvalidatePose();
            Renderer.NeedsUpdate = true;
        }

        public void SetLookAtTargetWorld(Vector3? targetWorld, CameraOrigin actorOrigin)
        {
            Vector3? targetComponent = null;
            if (targetWorld is { } world
                && Matrix4x4.Invert(CreatePreviewActorTransform(actorOrigin), out Matrix4x4 worldToComponent))
            {
                targetComponent = Vector3.Transform(world, worldToComponent);
            }
            Player.SetLookAtTargetComponent(targetComponent);
            Renderer.NeedsUpdate = true;
        }

        public Vector3 GetLookAtAnchorWorld(CameraOrigin actorOrigin)
        {
            Vector3 componentAnchor = Player.GetLookAtAnchorComponent() ?? new Vector3(0, 0, 160);
            return Vector3.Transform(componentAnchor, CreatePreviewActorTransform(actorOrigin));
        }

        public Matrix4x4[] CaptureGesturePose() => Player.CaptureGesturePose();

        public void SetHeldGesturePose(Matrix4x4[] componentPose)
        {
            AppliedGesture = null;
            Player.SetHeldGesturePose(componentPose);
            Renderer.NeedsUpdate = true;
        }

        public void HoldCurrentGesturePose()
        {
            AppliedGesture = null;
            if (!Player.GesturePlayer.HasAnimation)
            {
                return;
            }
            Player.GesturePlayer.ComputeSkinningMatrices();
            Player.HoldGesturePose = true;
            Renderer.NeedsUpdate = true;
        }
    }

    public sealed class DialogueSceneShopOption
    {
        public ExportEntry SceneGroup { get; init; }
        public string DisplayName { get; init; }
    }

    public sealed class DialogueSceneShopChoice : NotifyPropertyChangedBase
    {
        private DialogueSceneShopOption selectedOption;

        public DialogueTimelineSegment Segment { get; init; }
        public ExportEntry InterpData { get; init; }
        public string DisplayLabel { get; init; }
        public IReadOnlyList<DialogueSceneShopOption> Options { get; init; } = [];
        public DialogueSceneShopOption SelectedOption
        {
            get => selectedOption;
            set => SetProperty(ref selectedOption, value);
        }
    }

    private readonly record struct DialogueSceneShopSelectionKey(
        DialogueNodeReference SegmentReference, int InterpDataUIndex);

    internal static Matrix4x4 ComposeDialogueFaceFxLocal(Matrix4x4 gestureLocal,
        Matrix4x4 faceReferenceLocal, Matrix4x4 faceAnimatedLocal) =>
        Matrix4x4.Invert(faceReferenceLocal, out Matrix4x4 inverseFaceReference)
            ? gestureLocal * inverseFaceReference * faceAnimatedLocal
            : gestureLocal;

    private sealed class PreviewActorConfiguration
    {
        public string ActorTag { get; set; }
        public string DisplayName { get; set; }
        public bool BaseGameModelsOnly { get; set; }
        public string ModelName { get; set; }
        public string HeadModelName { get; set; }
        public string HairModelName { get; set; }
        public string FaceFxAssetName { get; set; }
        public DialogueActorConstructionCache Construction { get; set; }
        public float X { get; set; }
        public float Y { get; set; }
        public float Z { get; set; }
        public float Roll { get; set; }
        public float Pitch { get; set; }
        public float Yaw { get; set; }

        public CameraOrigin Origin
        {
            get => new(new Vector3(X, Y, Z), new Vector3(Roll, Pitch, Yaw));
            set
            {
                X = value.Location.X;
                Y = value.Location.Y;
                Z = value.Location.Z;
                Roll = value.Rotation.X;
                Pitch = value.Rotation.Y;
                Yaw = value.Rotation.Z;
            }
        }
    }

    private sealed class TrackMovePlaybackOption
    {
        public static readonly TrackMovePlaybackOption None = new() { DisplayName = "None" };

        public string DisplayName { get; init; }
        public string TabDisplayName { get; set; }
        public ExportEntry Group { get; init; }
        public ExportEntry TrackMove { get; init; }
        public CurveEditor3DModel Model { get; init; }
        public CurveEditor3DFovModel FovModel { get; set; }
        public InterpCurveFloat FovTrack => FovModel?.Track;
        public bool DisableMovement => TrackMove?.GetProperty<BoolProperty>("bDisableMovement")?.Value == true;
        public bool UseQuaternionInterpolation => TrackMove?.GetProperty<BoolProperty>("bUseQuatInterpolation")?.Value == true;
        public bool UsesLegacyStuntActorLocation =>
            TrackMove?.GetProperty<BoolProperty>("SFXCreatedBeforeStuntActorLocationChange")?.Value == true;
        public EInterpTrackMoveRotMode RotationMode => TrackMove?.GetProperty<EnumProperty>("RotMode")
            .GetEnumValOrDefault(EInterpTrackMoveRotMode.IMR_Keyframed) ?? EInterpTrackMoveRotMode.IMR_Keyframed;
        public string LookAtGroupName => TrackMove?.GetProperty<NameProperty>("LookAtGroupName")?.Value.Instanced;
    }

    private sealed class PreviewActorPlaybackState
    {
        public PreviewActorConfiguration Actor { get; init; }
        public TrackMovePlaybackOption TrackMove { get; set; }
        public CameraOrigin OriginalOrigin { get; set; }
        public EInterpTrackMoveFrame MoveFrame { get; set; }
    }

    private sealed class DirectorPlaybackOption
    {
        public static readonly DirectorPlaybackOption None = new() { DisplayName = "None" };

        public string DisplayName { get; init; }
        public ExportEntry DirectorTrack { get; init; }
        public IReadOnlyList<DirectorCameraCut> Cuts { get; init; } = [];
    }

    private sealed class DirectorCameraCut
    {
        public float Time { get; init; }
        public string GroupName { get; init; }
        public TrackMovePlaybackOption Camera { get; init; }
        public ExportEntry SwitchCameraTrack { get; init; }
        public string CameraActorTag { get; init; }
        public ExportEntry CameraActor { get; set; }
        public CameraOrigin? FallbackOrigin { get; set; }
        public float? FallbackFovDegrees { get; set; }
    }

    private sealed record PlacedCameraState(ExportEntry Actor, CameraOrigin Origin, float? FovDegrees);
    private sealed record ResolvedSwitchCamera(CameraOrigin Origin, float FovDegrees);

    private const float PreviewBodyMeshRelativeZ = StageBoneOriginResolver.StuntActorBodyMeshRelativeZ;
    internal const float ConversationSwitchCameraFovDegrees = 52.9f;
    private const int PlaybackUiFramesPerSecond = 20;
    private static readonly RenderPass[] RenderPasses = [RenderPass.Base, RenderPass.Hair, RenderPass.Lighting, RenderPass.Translucent];
    private static readonly object sessionLevelPathsLock = new();
    private static readonly List<string> sessionLevelPaths = [];
    private static IMEPackage sessionSourcePackage;

    private readonly CurveEditor3DModel model = new();
    private readonly List<IMEPackage> levelPackages = [];
    private readonly List<ActorProxy> levelActors = [];
    private readonly List<(ActorProxy Actor, Vector3 HitTestId, BoxSphereBounds Bounds)> visibleBackdropActors = [];
    private readonly List<string> levelPaths = [];
    private readonly ObservableCollection<PreviewActorConfiguration> previewActors = [];
    private readonly List<ActorModelSet> previewActorModels = [];
    private readonly PreviewActorWidgetTarget previewActorWidgetTarget = new();
    private readonly PackageCache previewActorGesturePackageCache = new();
    private IMEPackage dialoguePreviewFaceFxPackage;
    private StageConversationContext trackAnchorStageContext;
    private ConversationExtended trackAnchorConversation;
    private DialogueNodeExtended trackAnchorDialogueNode;
    private readonly Dictionary<PreviewActorConfiguration, FaceFXAnimSet> dialoguePreviewFaceFxAnimSets = [];
    private readonly ObservableCollection<GestureTrackOption> availableGestureTracks = [];
    private readonly Dictionary<PreviewActorConfiguration, GestureTrackOption> previewActorGestureAssignments = [];
    private readonly Dictionary<PreviewActorConfiguration, PreviewActorAnimationState> previewActorAnimationStates = [];
    private readonly Dictionary<string, HashSet<string>> dialoguePreviewActorTagAliases =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<PreviewActorConfiguration, TrackMovePlaybackOption> previewActorTrackAssignments = [];
    private readonly Dictionary<PreviewActorPlaybackState, CameraOrigin> resolvedActorOriginsScratch = [];
    private readonly Dictionary<PreviewActorConfiguration, CameraOrigin> actorOriginsScratch = [];
    private readonly Dictionary<PreviewActorConfiguration, CameraOrigin> finalActorOriginsScratch = [];
    private readonly List<TrackMovePlaybackOption> availableTrackMoves = [];
    private readonly ObservableCollection<TrackMovePlaybackOption> availableExtraTrackMoves = [];
    private readonly ObservableCollection<DirectorPlaybackOption> availableDirectorTracks = [];
    private readonly ObservableCollection<TrackMovePlaybackOption> characterTrackMoves = [];
    private readonly ObservableCollection<TrackMovePlaybackOption> cameraTrackMoves = [];
    private readonly HashSet<string> tracksWithVisibleKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<TrackMovePlaybackOption> dialoguePreviewCameraActors = [];
    private readonly Dictionary<string, PlacedCameraState> dialoguePlacedCameras =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PlacedCameraState> dialogueAuthoredCameraDefaults =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CameraOrigin> dialogueLookAtTargets =
        new(StringComparer.OrdinalIgnoreCase);
    private CameraOrigin dialoguePreviewInitialCameraOrigin;
    private LevelCameraPreset pendingDialogueLevelCameraPreset;
    private float dialoguePreviewInitialCameraFovDegrees = 60f;
    private AssetDB previewAssetDatabase;
    private List<MeshRecord> previewActorMeshes = [];
    private List<(string FileName, string ContentDir)> previewAssetFiles = [];
    private Dictionary<int, string> previewAssetFilePaths = [];
    private PreviewActorConfiguration selectedPreviewActor;
    private MEGame previewActorGame = MEGame.Unknown;
    private bool updatingPreviewActorControls;
    private bool previewActorWidgetActive;
    private IReadOnlyList<Vector3> trajectorySamples = [];
    private bool eventsAttached;
    private bool hasSnappedInitialCamera;
    private bool isPlayingMove;
    private bool isPlayingActor;
    private bool isPlayingDialogueTimeline;
    private bool updatingDialogueTimelineSlider;
    private bool updatingDialogueTimelineSelection;
    private bool resumeDialogueTimelineAfterScrub;
    private bool loadingDialogueTimelineSegment;
    private bool buildingDialogueRuntimeCache;
    private bool suppressDialogueCacheEditTracking;
    private float dialogueTimelineCurrentTime;
    private DialogueTimelineSegment activeDialogueTimelineSegment;
    private DialogueSegmentRuntime activeDialogueSegmentRuntime;
    private bool updatingMulticamControls;
    private bool playExtraTrackMove;
    private bool playDirectorMulticam;
    private bool sessionLevelsRestored;
    private bool trajectorySamplesDirty;
    private Button playMoveButton;
    private Button playActorButton;
    private readonly List<PreviewActorPlaybackState> playbackActors = [];
    private readonly List<ActorDirectionTrack> actorDirectionTracks = [];
    private readonly List<FaceOnlyVoEvent> faceOnlyVoEvents = [];
    private readonly ObservableCollection<DialogueTimelineSegment> dialogueTimelineSegments = [];
    private readonly ObservableCollection<DialogueTimelineSegment> dialogueTimelineGoToSegments = [];
    private readonly ObservableCollection<DialogueTimelineEdge> dialogueTimelineEdges = [];
    private readonly List<DialogueTimelineSegment> dialogueTimelineActivePath = [];
    private readonly Dictionary<DialogueNodeReference, DialogueTimelineSegment> dialogueTimelineSegmentsByReference = [];
    private readonly ObservableCollection<DialogueBranchOption> dialogueBranchOptions = [];
    private readonly Dictionary<string, DialogueNodeReference> dialogueBranchSelections = new(StringComparer.Ordinal);
    private readonly ObservableCollection<DialogueSceneShopChoice> activeDialogueSceneShopChoices = [];
    private readonly Dictionary<DialogueTimelineSegment, IReadOnlyList<DialogueSceneShopChoice>>
        dialogueSceneShopChoicesBySegment = [];
    private readonly Dictionary<DialogueSceneShopSelectionKey, DialogueSceneShopChoice>
        dialogueSceneShopChoicesByInterpData = [];
    private readonly Dictionary<DialogueSceneShopSelectionKey, int> dialogueSceneShopSelections = [];
    private readonly Dictionary<DialogueTimelineSegment, DialogueSegmentRuntime> dialogueRuntimeCache = [];
    private readonly Dictionary<DialogueTimelineSegment, Dictionary<string, DialogueSegmentRuntime>>
        dialogueSceneShopRuntimeCache = [];
    private readonly Dictionary<DialogueNodeExtended, IReadOnlyList<ExportEntry>> dialogueNodeInterpDataCache = [];
    private readonly Dictionary<string, ExportEntry> dialogueResolvedExportCache =
        new(StringComparer.OrdinalIgnoreCase);
    private IMEPackage dialoguePreviewWorkingPackage;
    private IMEPackage dialoguePreviewSourcePackage;
    private PackageEditorWindow dialoguePackageEditor;
    private readonly List<IMEPackage> dialoguePackagesAwaitingTreeReplacement = [];
    private int dialogueWorkingCommittedNameCount;
    private int dialogueWorkingCommittedImportCount;
    private int dialogueWorkingCommittedExportCount;
    private bool suppressDialoguePackageEditTracking;
    private readonly Dictionary<DialogueTimelineSegment, HashSet<int>> pendingDialogueWorkingPackageNodeRefreshes = [];
    private bool refreshingDialogueWorkingPackageNodeRuntime;
    private const int DialogueWorkingMemoryHistoryLimit = 20;
    private readonly List<DialogueWorkingMemorySnapshot> dialogueWorkingMemoryHistory = [];
    private readonly DispatcherTimer dialogueWorkingMemoryHistoryTimer;
    private readonly DispatcherTimer dialogueStageContextRefreshTimer;
    private int dialogueWorkingMemoryHistoryIndex = -1;
    private long dialogueWorkingMemoryPackageRevision;
    private long dialogueWorkingMemoryNextPackageRevision;
    private bool dialogueWorkingMemoryCapturePending;
    private bool applyingDialogueWorkingMemoryHistory;
    private readonly HashSet<DialogueNodeReference> dialogueWorkingMemoryPendingAffectedNodes = [];
    private readonly HashSet<DialogueTimelineSegment> pendingDialogueWorkingMemoryDerivedRefreshes = [];
    private IReadOnlyDictionary<DialogueWorkingMemoryRuntimeKey, DialogueWorkingMemoryRuntimeSnapshot>
        deferredDialogueWorkingMemoryRuntimeSnapshots;
    private bool updatingDialogueSceneShopControls;
    private DialogueTimelineSegment dialogueSceneShopContextSegment;
    private DialogueTimelineSegment displayedDialogueSceneShopSegment;
    private long lastPlaybackUiRefreshTimestamp;
    private long lastDialogueTimelineUiRefreshTimestamp;
    private DialogueCachePreset loadedDialogueCachePreset;
    private DialogueTimelineSegment dialogueTimelineStartSegment;
    private double dialogueTimelineTreeWidth = 230;
    private double dialogueTimelineTreeHeight = 82;
    private CurveEditor3DKeyframe selectedKeyframe;
    private CurveEditor3DFovKeyframe selectedFovKeyframe;
    private string currentExportName;
    private string sceneStatus = "Select an InterpTrackMove export, then optionally open a level backdrop.";
    private string playbackKeyframeStatus = "Not playing";
    private float playbackStartTime;
    private float playbackEndTime;
    private float playbackElapsed;
    private float playbackCurrentTime;
    private bool dialoguePreviewAudioStarted;
    private bool faceOnlyVoAudioStarted;
    private FaceOnlyVoEvent activeFaceOnlyVoEvent;
    private TrackMovePlaybackOption selectedExtraTrackMove;
    private DirectorPlaybackOption selectedDirectorPlayback;
    private TrackMovePlaybackOption primaryTrackMove;
    private DialogueNodePreviewConfiguration dialogueNodePreview;
    private DialogueNodePreviewConfiguration generatedDialogueActorConfiguration;
    private BioStageEditor dialogueStageCameraEditor;
    private NameReference? dialogueStageCameraName;
    private ExportEntry dialogueStageSwitchCameraTrack;
    private bool isDialogueConversationPreview;
    private CurveEditor3DModel registeredKeyframeModel;
    private CurveEditor3DFovModel registeredFovModel;
    private bool updatingKeyframeTrackTabs;
    private bool updatingTrackKeyVisibilityControls;
    private Vector3 pendingViewportKeyframeLocation;
    private Vector3 pendingViewportSelectedKeyframeLocation;
    private bool showCollision = Settings.LevelEditor_ShowCollision;
    private bool showLightIcons;
    private bool showFovIcons = true;
    private bool cameraFramingMode;
    private bool suppressTrackVisualizationForCameraPreview;
    private bool showVolumes = Settings.LevelEditor_ShowVolumes;
    private bool showVolumetrics;
    private bool unlit = Settings.LevelEditor_Unlit;
    private bool setAlphaToBlack = true;
    private bool showRedChannel = true;
    private bool showGreenChannel = true;
    private bool showBlueChannel = true;
    private bool showAlphaChannel = true;
    private System.Windows.Media.Color backgroundColor;
    private string cameraPositionX = "0";
    private string cameraPositionY = "0";
    private string cameraPositionZ = "0";
    private string cameraRotationX = "0";
    private string cameraRotationY = "0";
    private string cameraRotationZ = "0";
    private float cameraPositionStep = 10f;
    private float cameraRotationStep = 5f;
    private bool updatingCameraPositionText;
    private int cameraPositionEditorsFocused;
    private bool updatingCameraRotationText;
    private int cameraRotationEditorsFocused;
    private string selectedKeyframeInVal;
    private string selectedFovKeyframeInVal;
    private string locationScrubAxes = "X";
    private double locationScrubDragAccumulator;
    private double locationScrubPreviousHorizontalChange;
    private string fovScrubProperty = nameof(CurveEditor3DFovKeyframe.Value);
    private double fovScrubDragAccumulator;
    private double fovScrubPreviousHorizontalChange;
    private string rotationDialAxis = nameof(CurveEditor3DKeyframe.Pitch);
    private bool rotationDialDragging;
    private double rotationDialAngleAccumulator;
    private double rotationDialPreviousAngle;
    private string previewActorLocationScrubAxes = "X";
    private double previewActorLocationScrubAccumulator;
    private double previewActorLocationScrubPreviousHorizontalChange;
    private string previewActorRotationDialAxes = "Roll";
    private bool previewActorRotationDialDragging;
    private double previewActorRotationDialAngleAccumulator;
    private double previewActorRotationDialPreviousAngle;

    public IEnumerable<DialogueTimelineSegment> DialogueTimelineSegments => dialogueTimelineSegments;
    public IEnumerable<DialogueTimelineSegment> DialogueTimelineGoToSegments => dialogueTimelineGoToSegments;
    public IEnumerable<DialogueTimelineEdge> DialogueTimelineEdges => dialogueTimelineEdges;
    public IEnumerable<DialogueBranchOption> DialogueBranchOptions => dialogueBranchOptions;
    public IEnumerable<DialogueSceneShopChoice> ActiveDialogueSceneShopChoices => activeDialogueSceneShopChoices;
    public double DialogueTimelineTreeWidth
    {
        get => dialogueTimelineTreeWidth;
        private set => SetProperty(ref dialogueTimelineTreeWidth, value);
    }
    public double DialogueTimelineTreeHeight
    {
        get => dialogueTimelineTreeHeight;
        private set => SetProperty(ref dialogueTimelineTreeHeight, value);
    }

    private string SavedPreviewActorsPath => Path.Combine(AppDirectories.AppDataFolder,
        $"CurveEditor3DPreviewActors_{previewActorGame}.json");

    private DialogueNodePreviewConfiguration ActiveDialogueActorConfiguration =>
        dialogueNodePreview ?? generatedDialogueActorConfiguration;

    private CurveEditor3DModel ActiveModel => ActiveTrackMoveOption?.Model ?? model;

    private TrackMovePlaybackOption ActiveTrackMoveOption => SelectedPreviewEditorCategory switch
    {
        "Cameras" => CameraTrackMoveTabs?.SelectedItem as TrackMovePlaybackOption,
        "Characters" => CharacterTrackMoveTabs?.SelectedItem as TrackMovePlaybackOption,
        _ => null,
    };

    private string SelectedPreviewEditorCategory =>
        (PreviewEditorCategoryTabs?.SelectedItem as TabItem)?.Tag as string ?? "Actors";

    private bool IsTrackEditorCategorySelected => SelectedPreviewEditorCategory is "Characters" or "Cameras";

    private bool AreActiveTrackKeysVisible => IsTrackEditorCategorySelected
        && ActiveTrackMoveOption?.TrackMove is { } trackMove
        && tracksWithVisibleKeys.Contains(GetTrackMoveEditingKey(trackMove));

    private CurveEditor3DFovModel ActiveFovModel => ActiveTrackMoveOption?.FovModel;

    private ExportEntry ActiveTrackMoveExport => ActiveModel.Export ?? CurrentLoadedExport;

    private CameraOrigin? ActiveTrackCoordinateBasis =>
        GetTrackMoveFrame(ActiveTrackMoveExport) == EInterpTrackMoveFrame.IMF_AnchorObject
        && TrackAnchorOrigin is { } anchor
            ? anchor
            : null;

    public CurveEditor3D() : base("3D Curve Editor")
    {
        RenderContext = new LevelEditorRenderContext
        {
            ConstrainedAspectRatio = 16f / 9f,
            UseGameShaderMeshPreviews = true,
            UseGameShaders = true,
            UseGameShaderStaticMeshPreviews = true,
            UseSrgbColorManagement = true,
            ShowCameraPositionInStatsOverlay = false,
        };
        backgroundColor = LevelEditor.GetThemeDefaultBackgroundColor();
        RenderContext.BackgroundColor = backgroundColor;
        RenderContext.ShowLightIcons = showLightIcons;
        RenderContext.ShowEmitterIcons = false;
        RenderContext.ShowPointsOfInterest = false;
        RenderContext.SetShowEmitterVfx(false);
        preferredLightingMode = unlit ? ViewportLightingMode.Unlit : ViewportLightingMode.Level;
        ApplyEffectiveLightingMode();
        InterpModes = Enum.GetValues<EInterpCurveMode>();
        LoadCommands();
        InitializeComponent();
        dialogueWorkingMemoryHistoryTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(350),
        };
        dialogueWorkingMemoryHistoryTimer.Tick += DialogueWorkingMemoryHistoryTimer_Tick;
        dialogueStageContextRefreshTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(125),
        };
        dialogueStageContextRefreshTimer.Tick += DialogueStageContextRefreshTimer_Tick;
        // Match Level Editor input scheduling so background resource preparation yields during interaction.
        PreviewMouseMove += (_, _) => RenderContext.NotifyUserActivity();
        PreviewMouseDown += (_, _) => RenderContext.NotifyUserActivity();
        PreviewMouseWheel += (_, _) => RenderContext.NotifyUserActivity();
        PreviewKeyDown += (_, _) => RenderContext.NotifyUserActivity();
        PreviewActorListBox.ItemsSource = previewActors;
        DialoguePreviewActorListBox.ItemsSource = previewActors;
        PreviewActorGestureComboBox.ItemsSource = availableGestureTracks;
        ExtraTrackMoveComboBox.ItemsSource = availableExtraTrackMoves;
        DirectorTrackComboBox.ItemsSource = availableDirectorTracks;
        CharacterTrackMoveTabs.ItemsSource = characterTrackMoves;
        CameraTrackMoveTabs.ItemsSource = cameraTrackMoves;
        ConfigureKeyframeContextMenu();
        SceneViewer.Context = RenderContext;
        RenderContext.EnableTransformWidget();
        previewActorWidgetTarget.TransformChanged = PreviewActorGizmo_TransformChanged;
        ThemeManager.ThemeChanged += OnThemeChanged;
        model.Changed += Model_Changed;
        RenderContext.UpdateScene += UpdatePlayback;
    }

    public LevelEditorRenderContext RenderContext { get; }

    public static ExportEntry FindDialoguePreviewTrackMove(ExportEntry interpData)
    {
        if (interpData is null)
        {
            return null;
        }

        return FindDialoguePreviewTrackMove(interpData, GetAllInterpPlaybackGroups(interpData));
    }

    private ExportEntry FindSelectedDialoguePreviewTrackMove(ExportEntry interpData) =>
        FindDialoguePreviewTrackMove(interpData, GetSelectedInterpGroups(interpData));

    private static ExportEntry FindDialoguePreviewTrackMove(ExportEntry interpData,
        IReadOnlyList<ExportEntry> groups)
    {
        ExportEntry directorTrack = groups.SelectMany(group => GetReferencedExports(group, "InterpTracks"))
            .FirstOrDefault(track => track.ClassName == "InterpTrackDirector");
        if (directorTrack is not null)
        {
            HashSet<string> directedGroups = directorTrack
                .GetProperty<ArrayProperty<StructProperty>>("CutTrack")?
                .Select(cut => cut.GetProp<NameProperty>("TargetCamGroup")?.Value.Instanced)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];
            ExportEntry directedCamera = groups
                .Where(group => directedGroups.Contains(GetInterpGroupName(group)))
                .SelectMany(group => GetReferencedExports(group, "InterpTracks"))
                .FirstOrDefault(track => track.ClassName == "InterpTrackMove");
            if (directedCamera is not null)
            {
                return directedCamera;
            }
        }

        ExportEntry fallbackCamera = groups
            .Where(group => GetInterpGroupName(group).StartsWith("Cam", StringComparison.OrdinalIgnoreCase))
            .SelectMany(group => GetReferencedExports(group, "InterpTracks"))
            .FirstOrDefault(track => track.ClassName == "InterpTrackMove");
        return fallbackCamera ?? groups.SelectMany(group => GetReferencedExports(group, "InterpTracks"))
            .FirstOrDefault(track => track.ClassName == "InterpTrackMove");
    }

    internal void ConfigureDialogueNodePreview(ConversationExtended conversation, DialogueNodeExtended node,
        IReadOnlyList<DialogueNodePreviewActor> actors, IReadOnlyList<string> levelPaths,
        StageConversationContext stageContext, DialoguePreviewPlayerSelection playerSelection,
        IReadOnlyDictionary<string, string> henchmanAssignments, LevelCameraPreset cameraPreset = null) =>
        ConfigureDialoguePreview(conversation, node, actors, levelPaths, stageContext, playerSelection,
            henchmanAssignments, cachePreset: null, newCacheLabel: null, conversationPreview: false, cameraPreset);

    internal void ConfigureDialogueConversationPreview(ConversationExtended conversation, DialogueNodeExtended startNode,
        IReadOnlyList<DialogueNodePreviewActor> actors, IReadOnlyList<string> levelPaths,
        StageConversationContext stageContext, DialoguePreviewPlayerSelection playerSelection,
        IReadOnlyDictionary<string, string> henchmanAssignments, DialogueCachePreset cachePreset,
        string newCacheLabel, LevelCameraPreset cameraPreset = null) =>
        ConfigureDialoguePreview(conversation, startNode, actors, levelPaths, stageContext, playerSelection,
            henchmanAssignments, cachePreset, newCacheLabel, conversationPreview: true, cameraPreset);

    private void ConfigureDialoguePreview(ConversationExtended conversation, DialogueNodeExtended startNode,
        IReadOnlyList<DialogueNodePreviewActor> actors, IReadOnlyList<string> levelPaths,
        StageConversationContext stageContext, DialoguePreviewPlayerSelection playerSelection,
        IReadOnlyDictionary<string, string> henchmanAssignments, DialogueCachePreset cachePreset,
        string newCacheLabel, bool conversationPreview, LevelCameraPreset cameraPreset)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        ArgumentNullException.ThrowIfNull(startNode);
        ArgumentNullException.ThrowIfNull(actors);
        ArgumentNullException.ThrowIfNull(levelPaths);
        ArgumentNullException.ThrowIfNull(stageContext);
        ArgumentNullException.ThrowIfNull(playerSelection);
        ArgumentNullException.ThrowIfNull(henchmanAssignments);
        ReleaseTrackAnchorStageContext();
        dialogueBranchSelections.Clear();
        dialogueSceneShopSelections.Clear();
        dialogueSceneShopChoicesBySegment.Clear();
        dialogueSceneShopChoicesByInterpData.Clear();
        activeDialogueSceneShopChoices.Clear();
        displayedDialogueSceneShopSegment = null;
        loadedDialogueCachePreset = null;
        pendingDialogueLevelCameraPreset = cameraPreset;
        isDialogueConversationPreview = conversationPreview;
        dialogueNodeInterpDataCache.Clear();
        DisposeDialoguePackageEditor();
        if (conversationPreview)
        {
            InitializeDialogueWorkingPackage(conversation.Export.FileRef, startNode.InterpData?.UIndex ?? 0);
        }
        dialogueNodePreview = new DialogueNodePreviewConfiguration(conversation, startNode, actors, levelPaths, stageContext,
            playerSelection, henchmanAssignments, cachePreset, newCacheLabel, 0);
        BuildDialoguePreviewActorTagAliases(actors, stageContext);
        dialogueNodePreview = dialogueNodePreview with { VoStartTime = GetDialogueNodeVoStartTime(startNode) };
        BuildDialogueTimeline(startNode);
        DialoguePreviewActorPanel.Visibility = Visibility.Visible;
        DialoguePreviewActorPanelSplitter.Visibility = Visibility.Visible;
        DialoguePackageEditorTab.Visibility = conversationPreview ? Visibility.Visible : Visibility.Collapsed;
        DialoguePreviewLeftTabs.SelectedIndex = 0;
        DialoguePreviewActorPanel.Width = 260;
        DialogueTimelinePanel.Visibility = conversationPreview ? Visibility.Visible : Visibility.Collapsed;
        DialogueTimelineSplitter.Visibility = conversationPreview ? Visibility.Visible : Visibility.Collapsed;
        DialogueTimelineRow.MinHeight = conversationPreview ? 140 : 0;
        DialogueTimelineRow.Height = conversationPreview ? new GridLength(260) : new GridLength(0);
        PreviewEditorPanel.Visibility = Visibility.Visible;
        GenerateDialogueSceneActorsButton.Visibility = Visibility.Collapsed;
        DialogueNodeCommitButton.Visibility = conversationPreview ? Visibility.Visible : Visibility.Collapsed;
        DialogueCacheCommitAllButton.Visibility = conversationPreview ? Visibility.Visible : Visibility.Collapsed;
        DialogueWorkingMemoryHistorySeparator.Visibility = conversationPreview ? Visibility.Visible : Visibility.Collapsed;
        DialogueWorkingMemoryUndoButton.Visibility = conversationPreview ? Visibility.Visible : Visibility.Collapsed;
        DialogueWorkingMemoryRedoButton.Visibility = conversationPreview ? Visibility.Visible : Visibility.Collapsed;
        DialogueCacheLoadingOverlay.Visibility = Visibility.Collapsed;
        SceneViewer.Visibility = Visibility.Visible;
        PreviewActorModelSelectionPanel.Visibility = Visibility.Collapsed;
        // Dialogue actors are attached to authored TrackMove splines. Their vertical position is
        // part of that spline (stairs, lifts, ramps, and similar movement), so the standalone curve
        // editor's manual Z override must never be allowed to flatten dialogue playback.
        ActorPlaybackTrackZCheckBox.IsChecked = true;
        ActorPlaybackTrackZCheckBox.IsEnabled = false;
        SetDialogueStageCameraEditorAvailability(false,
            "No active switch-camera stage bone has been resolved yet.");
    }

    private void InitializeDialogueWorkingPackage(IMEPackage sourcePackage, int initialUIndex)
    {
        ArgumentNullException.ThrowIfNull(sourcePackage);

        dialoguePreviewSourcePackage = sourcePackage;
        using MemoryStream snapshot = sourcePackage.SaveToStream(false);
        snapshot.Position = 0;
        dialoguePreviewWorkingPackage = MEPackageHandler.OpenMEPackageFromStream(snapshot,
            sourcePackage.FilePath, useSharedPackageCache: false);
        dialoguePreviewWorkingPackage.IsMemoryPackage = true;
        dialoguePreviewWorkingPackage.WeakUsers.Add(this);
        dialogueWorkingCommittedNameCount = dialoguePreviewWorkingPackage.Names.Count;
        dialogueWorkingCommittedImportCount = dialoguePreviewWorkingPackage.Imports.Count;
        dialogueWorkingCommittedExportCount = dialoguePreviewWorkingPackage.Exports.Count;

        dialoguePackageEditor = new PackageEditorWindow(submitTelemetry: false);
        dialoguePackageEditor.PropertyChanged += DialoguePackageEditor_PropertyChanged;
        _ = new System.Windows.Interop.WindowInteropHelper(dialoguePackageEditor).EnsureHandle();
        dialoguePackageEditor.LoadPackage(dialoguePreviewWorkingPackage, initialUIndex);
        dialoguePackageEditor.SetEmbeddedTreeScope([]);
        FrameworkElement workspace = dialoguePackageEditor.PackageEditorWorkspace;
        workspace.Loaded += DialoguePackageEditorWorkspace_Loaded;
        if (workspace.Parent is Panel parent)
        {
            parent.Children.Remove(workspace);
        }
        workspace.DataContext = dialoguePackageEditor;
        DialoguePackageEditorHost.Content = workspace;
    }

    private void DialoguePackageEditorWorkspace_Loaded(object sender, RoutedEventArgs e)
    {
        if (dialoguePackageEditor is null || sender is not FrameworkElement workspace
                                            || Window.GetWindow(workspace) is not { } hostWindow
                                            || ReferenceEquals(hostWindow, dialoguePackageEditor))
        {
            return;
        }

        // PackageEditorWindow remains alive as the controller for its rehosted workspace. Make the visible
        // preview its native owner so every popup or dialog created by Package Editor stays above this host.
        dialoguePackageEditor.Owner = hostWindow;
    }

    private void DisposeDialoguePackageEditor()
    {
        ClearDialogueWorkingMemoryHistory();
        if (DialoguePackageEditorHost is not null)
        {
            DialoguePackageEditorHost.Content = null;
        }

        IMEPackage workingPackage = dialoguePreviewWorkingPackage;
        if (workingPackage is not null)
        {
            workingPackage.WeakUsers.Remove(this);
        }
        if (dialoguePackageEditor is not null)
        {
            dialoguePackageEditor.PackageEditorWorkspace.Loaded -= DialoguePackageEditorWorkspace_Loaded;
            dialoguePackageEditor.Owner = null;
            dialoguePackageEditor.PropertyChanged -= DialoguePackageEditor_PropertyChanged;
            if (workingPackage is not null && ReferenceEquals(dialoguePackageEditor.Pcc, workingPackage))
            {
                workingPackage.Release(dialoguePackageEditor);
            }
            dialoguePackageEditor.Close();
            dialoguePackageEditor = null;
        }
        foreach (IMEPackage pendingPackage in dialoguePackagesAwaitingTreeReplacement)
        {
            pendingPackage.Dispose();
        }
        dialoguePackagesAwaitingTreeReplacement.Clear();
        workingPackage?.Dispose();
        dialoguePreviewWorkingPackage = null;
        dialoguePreviewSourcePackage = null;
        dialogueWorkingCommittedNameCount = 0;
        dialogueWorkingCommittedImportCount = 0;
        dialogueWorkingCommittedExportCount = 0;
        suppressDialoguePackageEditTracking = false;
        pendingDialogueWorkingPackageNodeRefreshes.Clear();
        refreshingDialogueWorkingPackageNodeRuntime = false;
    }

    private void ClearDialogueWorkingMemoryHistory()
    {
        dialogueWorkingMemoryHistoryTimer?.Stop();
        dialogueWorkingMemoryCapturePending = false;
        dialogueWorkingMemoryHistory.Clear();
        dialogueWorkingMemoryHistoryIndex = -1;
        dialogueWorkingMemoryPackageRevision = 0;
        dialogueWorkingMemoryNextPackageRevision = 0;
        dialogueWorkingMemoryPendingAffectedNodes.Clear();
        pendingDialogueWorkingMemoryDerivedRefreshes.Clear();
        deferredDialogueWorkingMemoryRuntimeSnapshots = null;
        UpdateDialogueWorkingMemoryHistoryButtons();
    }

    private void ResetDialogueWorkingMemoryHistory()
    {
        ClearDialogueWorkingMemoryHistory();
        if (!isDialogueConversationPreview || dialoguePreviewWorkingPackage is null
                                           || dialogueRuntimeCache.Count == 0)
        {
            return;
        }

        try
        {
            dialogueWorkingMemoryHistory.Add(CaptureDialogueWorkingMemorySnapshot());
            dialogueWorkingMemoryHistoryIndex = 0;
            dialogueWorkingMemoryPendingAffectedNodes.Clear();
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException
                                                              or InvalidOperationException)
        {
            SceneStatus = $"Unable to initialize working-memory history: {exception.Message}";
        }
        UpdateDialogueWorkingMemoryHistoryButtons();
    }

    private DialogueWorkingMemorySnapshot CaptureDialogueWorkingMemorySnapshot()
    {
        byte[] packageData = dialogueWorkingMemoryHistoryIndex >= 0
                             && dialogueWorkingMemoryHistoryIndex < dialogueWorkingMemoryHistory.Count
                             && dialogueWorkingMemoryHistory[dialogueWorkingMemoryHistoryIndex].PackageRevision
                             == dialogueWorkingMemoryPackageRevision
            ? dialogueWorkingMemoryHistory[dialogueWorkingMemoryHistoryIndex].PackageData
            : null;
        if (packageData is null)
        {
            using MemoryStream packageStream = dialoguePreviewWorkingPackage.SaveToStream(false);
            packageData = packageStream.ToArray();
        }

        var runtimes = dialogueWorkingMemoryHistoryIndex >= 0
                       && dialogueWorkingMemoryHistoryIndex < dialogueWorkingMemoryHistory.Count
            ? dialogueWorkingMemoryHistory[dialogueWorkingMemoryHistoryIndex].Runtimes.ToDictionary()
            : new Dictionary<DialogueWorkingMemoryRuntimeKey, DialogueWorkingMemoryRuntimeSnapshot>();
        IEnumerable<KeyValuePair<DialogueTimelineSegment, Dictionary<string, DialogueSegmentRuntime>>>
            runtimeSources = runtimes.Count == 0 || dialogueWorkingMemoryPendingAffectedNodes.Count == 0
                ? dialogueSceneShopRuntimeCache
                : dialogueSceneShopRuntimeCache.Where(pair =>
                    dialogueWorkingMemoryPendingAffectedNodes.Contains(pair.Key.Reference));
        foreach ((DialogueTimelineSegment segment, Dictionary<string, DialogueSegmentRuntime> variants) in
                 runtimeSources)
        {
            foreach ((string variantKey, DialogueSegmentRuntime runtime) in variants)
            {
                runtimes[new DialogueWorkingMemoryRuntimeKey(segment.Reference, variantKey)] =
                    CaptureDialogueWorkingMemoryRuntime(runtime);
            }
        }

        var pendingRefreshes = pendingDialogueWorkingPackageNodeRefreshes.ToDictionary(
            pair => pair.Key.Reference,
            pair => (IReadOnlySet<int>)pair.Value.ToHashSet());
        return new DialogueWorkingMemorySnapshot(
            packageData,
            dialogueWorkingMemoryPackageRevision,
            runtimes,
            pendingRefreshes,
            dialogueWorkingMemoryPendingAffectedNodes.ToHashSet(),
            dialoguePreviewWorkingPackage.Imports.Where(entry => entry.HeaderChanged)
                .Select(entry => entry.UIndex).ToHashSet(),
            dialoguePreviewWorkingPackage.Exports.Where(entry => entry.HeaderChanged)
                .Select(entry => entry.UIndex).ToHashSet(),
            dialoguePreviewWorkingPackage.Exports.Where(entry => entry.DataChanged)
                .Select(entry => entry.UIndex).ToHashSet());
    }

    private static DialogueWorkingMemoryRuntimeSnapshot CaptureDialogueWorkingMemoryRuntime(
        DialogueSegmentRuntime runtime) => new(
        runtime.HasPendingPreviewChanges,
        runtime.HasPendingPackageChanges,
        runtime.ActorOriginOverrides.ToDictionary(StringComparer.OrdinalIgnoreCase),
        runtime.ActorTrackAssignments.ToDictionary(pair => pair.Key,
            pair => (pair.Value.TrackMove.UIndex, pair.Value.Group?.UIndex ?? 0),
            StringComparer.OrdinalIgnoreCase),
        runtime.ActorGestureAssignments.ToDictionary(pair => pair.Key,
            pair => (pair.Value.Track.UIndex, pair.Value.Group?.UIndex ?? 0),
            StringComparer.OrdinalIgnoreCase),
        runtime.TrackMoves.Select(option => option.Model).Where(model => model?.Export is not null)
            .DistinctBy(model => model.Export.UIndex)
            .ToDictionary(model => model.Export.UIndex, model => model.CreateCacheSnapshot()),
        runtime.TrackMoves.Select(option => option.FovModel).Where(model => model?.Export is not null)
            .DistinctBy(model => model.Export.UIndex)
            .ToDictionary(model => model.Export.UIndex, model => model.CreateCacheSnapshot()));

    private void ScheduleDialogueWorkingMemoryCapture()
    {
        if (!isDialogueConversationPreview || dialoguePreviewWorkingPackage is null
                                           || dialogueWorkingMemoryHistoryIndex < 0
                                           || applyingDialogueWorkingMemoryHistory
                                           || suppressDialogueCacheEditTracking
                                           || suppressDialoguePackageEditTracking)
        {
            return;
        }

        dialogueWorkingMemoryCapturePending = true;
        if (activeDialogueTimelineSegment is not null)
        {
            dialogueWorkingMemoryPendingAffectedNodes.Add(activeDialogueTimelineSegment.Reference);
        }
        foreach (DialogueTimelineSegment segment in pendingDialogueWorkingPackageNodeRefreshes.Keys)
        {
            dialogueWorkingMemoryPendingAffectedNodes.Add(segment.Reference);
        }
        dialogueWorkingMemoryHistoryTimer.Stop();
        dialogueWorkingMemoryHistoryTimer.Start();
        UpdateDialogueWorkingMemoryHistoryButtons();
    }

    private void DialogueWorkingMemoryHistoryTimer_Tick(object sender, EventArgs e)
    {
        dialogueWorkingMemoryHistoryTimer.Stop();
        CapturePendingDialogueWorkingMemoryHistory();
    }

    private void CapturePendingDialogueWorkingMemoryHistory()
    {
        if (!dialogueWorkingMemoryCapturePending || dialoguePreviewWorkingPackage is null
                                                  || dialogueWorkingMemoryHistoryIndex < 0)
        {
            return;
        }

        dialogueWorkingMemoryCapturePending = false;
        if (dialogueWorkingMemoryHistoryIndex + 1 < dialogueWorkingMemoryHistory.Count)
        {
            dialogueWorkingMemoryHistory.RemoveRange(dialogueWorkingMemoryHistoryIndex + 1,
                dialogueWorkingMemoryHistory.Count - dialogueWorkingMemoryHistoryIndex - 1);
        }
        try
        {
            dialogueWorkingMemoryHistory.Add(CaptureDialogueWorkingMemorySnapshot());
            dialogueWorkingMemoryHistoryIndex = dialogueWorkingMemoryHistory.Count - 1;
            dialogueWorkingMemoryPendingAffectedNodes.Clear();
            if (dialogueWorkingMemoryHistory.Count > DialogueWorkingMemoryHistoryLimit)
            {
                dialogueWorkingMemoryHistory.RemoveAt(0);
                dialogueWorkingMemoryHistoryIndex--;
            }
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException
                                                              or InvalidOperationException)
        {
            SceneStatus = $"Unable to capture working-memory history: {exception.Message}";
        }
        UpdateDialogueWorkingMemoryHistoryButtons();
    }

    private void UpdateDialogueWorkingMemoryHistoryButtons()
    {
        if (DialogueWorkingMemoryUndoButton is null || DialogueWorkingMemoryRedoButton is null)
        {
            return;
        }

        DialogueWorkingMemoryUndoButton.IsEnabled = !applyingDialogueWorkingMemoryHistory
                                                     && dialoguePackageEditor?.IsBusy != true
                                                     && (dialogueWorkingMemoryHistoryIndex > 0
                                                         || dialogueWorkingMemoryCapturePending);
        DialogueWorkingMemoryRedoButton.IsEnabled = !applyingDialogueWorkingMemoryHistory
                                                     && dialoguePackageEditor?.IsBusy != true
                                                     && !dialogueWorkingMemoryCapturePending
                                                     && dialogueWorkingMemoryHistoryIndex >= 0
                                                     && dialogueWorkingMemoryHistoryIndex + 1
                                                     < dialogueWorkingMemoryHistory.Count;
    }

    private async void DialogueWorkingMemoryUndo_Click(object sender, RoutedEventArgs e)
    {
        dialogueWorkingMemoryHistoryTimer.Stop();
        CapturePendingDialogueWorkingMemoryHistory();
        if (dialogueWorkingMemoryHistoryIndex <= 0)
        {
            return;
        }

        int targetIndex = dialogueWorkingMemoryHistoryIndex - 1;
        IReadOnlySet<DialogueNodeReference> affectedNodes =
            dialogueWorkingMemoryHistory[dialogueWorkingMemoryHistoryIndex].AffectedNodes;
        if (await ApplyDialogueWorkingMemorySnapshotAsync(dialogueWorkingMemoryHistory[targetIndex], "Undid",
                affectedNodes)
                .ConfigureAwait(true))
        {
            dialogueWorkingMemoryHistoryIndex = targetIndex;
        }
        UpdateDialogueWorkingMemoryHistoryButtons();
    }

    private async void DialogueWorkingMemoryRedo_Click(object sender, RoutedEventArgs e)
    {
        if (dialogueWorkingMemoryCapturePending || dialogueWorkingMemoryHistoryIndex < 0
                                                || dialogueWorkingMemoryHistoryIndex + 1
                                                >= dialogueWorkingMemoryHistory.Count)
        {
            return;
        }

        int targetIndex = dialogueWorkingMemoryHistoryIndex + 1;
        DialogueWorkingMemorySnapshot target = dialogueWorkingMemoryHistory[targetIndex];
        if (await ApplyDialogueWorkingMemorySnapshotAsync(target, "Redid", target.AffectedNodes)
                .ConfigureAwait(true))
        {
            dialogueWorkingMemoryHistoryIndex = targetIndex;
        }
        UpdateDialogueWorkingMemoryHistoryButtons();
    }

    private async Task<bool> ApplyDialogueWorkingMemorySnapshotAsync(DialogueWorkingMemorySnapshot snapshot,
        string action, IReadOnlySet<DialogueNodeReference> affectedNodes)
    {
        if (snapshot is null || dialoguePreviewWorkingPackage is null || applyingDialogueWorkingMemoryHistory)
        {
            return false;
        }

        PauseDialogueTimeline();
        float restoreTime = dialogueTimelineCurrentTime;
        int packageEditorSelection = dialoguePackageEditor?.SelectedItem?.UIndex ?? 0;
        bool previousPackageSuppression = suppressDialoguePackageEditTracking;
        bool previousCacheSuppression = suppressDialogueCacheEditTracking;
        applyingDialogueWorkingMemoryHistory = true;
        suppressDialoguePackageEditTracking = true;
        suppressDialogueCacheEditTracking = true;
        UpdateDialogueWorkingMemoryHistoryButtons();
        try
        {
            using var stream = new MemoryStream(snapshot.PackageData, writable: false);
            IMEPackage snapshotPackage = MEPackageHandler.OpenMEPackageFromStream(stream,
                dialoguePreviewWorkingPackage.FilePath, useSharedPackageCache: false);
            bool packageStructureMatches = snapshotPackage.Names.Count == dialoguePreviewWorkingPackage.Names.Count
                                           && snapshotPackage.Imports.Count == dialoguePreviewWorkingPackage.Imports.Count
                                           && snapshotPackage.Exports.Count == dialoguePreviewWorkingPackage.Exports.Count;
            bool replacedWorkingPackage = false;
            IReadOnlySet<int> restoredExportIndexes = new HashSet<int>();
            if (packageStructureMatches)
            {
                try
                {
                    restoredExportIndexes = ApplyDialogueWorkingPackageDataInPlace(snapshotPackage, snapshot);
                }
                finally
                {
                    snapshotPackage.Dispose();
                }
            }
            else if (!await ReplaceDialogueWorkingPackageAsync(snapshotPackage, packageEditorSelection)
                         .ConfigureAwait(true))
            {
                return false;
            }
            else
            {
                replacedWorkingPackage = true;
            }

            RestoreDialogueWorkingPackagePendingFlags(snapshot);
            ApplyDialogueWorkingMemoryRuntimeSnapshots(snapshot, affectedNodes, replacedWorkingPackage);
            RestoreDialogueWorkingMemoryPendingRefreshes(snapshot);
            QueueDialogueWorkingMemoryRefreshForExports(restoredExportIndexes);
            MarkDialogueWorkingMemoryDerivedSnapshotsDirty(affectedNodes);
            dialogueWorkingMemoryPackageRevision = snapshot.PackageRevision;
            DialoguePackageEditorTab.Header = HasDialogueWorkingPackageChanges()
                ? "Package Editor *"
                : "Package Editor";

            activeDialogueTimelineSegment = null;
            activeDialogueSegmentRuntime = null;
            dialogueTimelineCurrentTime = restoreTime;
            ApplyDialogueTimelineAtTime(restoreTime, reconstruct: true);
            QueueDialoguePackageEditorScopeRefresh();
            NavigateDialoguePackageEditorToActiveNode();
            UpdateDialogueNodeCommitButton();
            SceneStatus = $"{action} the last dialogue working-memory change.";

            // Package notifications are batched for 50 ms. Keep history tracking suppressed until the
            // Package Editor has consumed the restore notifications so they cannot become a new edit.
            await Task.Delay(100).ConfigureAwait(true);
            return true;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException
                                                              or InvalidOperationException)
        {
            MessageBox.Show(Window.GetWindow(this), $"Unable to restore dialogue working memory:\n{exception.Message}",
                "Undo/Redo", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
        finally
        {
            suppressDialogueCacheEditTracking = previousCacheSuppression;
            suppressDialoguePackageEditTracking = previousPackageSuppression;
            applyingDialogueWorkingMemoryHistory = false;
            UpdateDialogueWorkingMemoryHistoryButtons();
        }
    }

    private IReadOnlySet<int> ApplyDialogueWorkingPackageDataInPlace(IMEPackage snapshotPackage,
        DialogueWorkingMemorySnapshot snapshot)
    {
        IMEPackage workingPackage = dialoguePreviewWorkingPackage;
        var restoredExportIndexes = new HashSet<int>();
        for (int index = 0; index < workingPackage.Names.Count; index++)
        {
            if (!string.Equals(workingPackage.Names[index], snapshotPackage.Names[index], StringComparison.Ordinal))
            {
                workingPackage.replaceName(index, snapshotPackage.Names[index]);
            }
        }
        for (int index = 0; index < workingPackage.Imports.Count; index++)
        {
            ImportEntry workingImport = workingPackage.Imports[index];
            ImportEntry restoredImport = snapshotPackage.Imports[index];
            if (!workingImport.Header.SequenceEqual(restoredImport.Header))
            {
                workingImport.Header = restoredImport.Header;
            }
            workingImport.HeaderChanged = snapshot.PendingImportHeaders.Contains(workingImport.UIndex);
            workingImport.EntryHasPendingChanges = workingImport.HeaderChanged;
        }
        for (int index = 0; index < workingPackage.Exports.Count; index++)
        {
            ExportEntry workingExport = workingPackage.Exports[index];
            ExportEntry restoredExport = snapshotPackage.Exports[index];
            if (!workingExport.Header.SequenceEqual(restoredExport.Header))
            {
                workingExport.Header = restoredExport.Header;
                restoredExportIndexes.Add(workingExport.UIndex);
            }
            if (!workingExport.Data.SequenceEqual(restoredExport.Data))
            {
                workingExport.Data = restoredExport.Data;
                restoredExportIndexes.Add(workingExport.UIndex);
            }
            workingExport.HeaderChanged = snapshot.PendingExportHeaders.Contains(workingExport.UIndex);
            workingExport.DataChanged = snapshot.PendingExportData.Contains(workingExport.UIndex);
            workingExport.EntryHasPendingChanges = workingExport.HeaderChanged || workingExport.DataChanged;
        }
        return restoredExportIndexes;
    }

    private Task<bool> ReplaceDialogueWorkingPackageAsync(IMEPackage restoredPackage,
        int packageEditorSelection)
    {
        IMEPackage oldPackage = dialoguePreviewWorkingPackage;
        try
        {
            oldPackage.WeakUsers.Remove(this);
            restoredPackage.IsMemoryPackage = true;
            restoredPackage.WeakUsers.Add(this);
            dialoguePreviewWorkingPackage = restoredPackage;
            dialoguePackageEditor.LoadPackage(restoredPackage, packageEditorSelection,
                preserveExistingTreeUntilLoaded: true);

            dialogueRuntimeCache.Clear();
            dialogueSceneShopRuntimeCache.Clear();
            dialogueNodeInterpDataCache.Clear();
            dialogueResolvedExportCache.Clear();
            pendingDialogueWorkingPackageNodeRefreshes.Clear();
            BuildDialogueSceneShopChoices();
            dialoguePackagesAwaitingTreeReplacement.Add(oldPackage);
            return Task.FromResult(true);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException
                                                      or InvalidOperationException)
        {
            restoredPackage.WeakUsers.Remove(this);
            oldPackage.WeakUsers.Add(this);
            dialoguePreviewWorkingPackage = oldPackage;
            dialoguePackageEditor.LoadPackage(oldPackage, packageEditorSelection,
                preserveExistingTreeUntilLoaded: true);
            restoredPackage.Dispose();
            MessageBox.Show(Window.GetWindow(this),
                $"The requested history state could not restore its package structure:\n{exception.Message}",
                "Undo/Redo", MessageBoxButton.OK, MessageBoxImage.Error);
            return Task.FromResult(false);
        }
    }

    private void RestoreDialogueWorkingPackagePendingFlags(DialogueWorkingMemorySnapshot snapshot)
    {
        foreach (ImportEntry import in dialoguePreviewWorkingPackage.Imports)
        {
            import.HeaderChanged = snapshot.PendingImportHeaders.Contains(import.UIndex);
            import.EntryHasPendingChanges = import.HeaderChanged;
        }
        foreach (ExportEntry export in dialoguePreviewWorkingPackage.Exports)
        {
            export.HeaderChanged = snapshot.PendingExportHeaders.Contains(export.UIndex);
            export.DataChanged = snapshot.PendingExportData.Contains(export.UIndex);
            export.EntryHasPendingChanges = export.HeaderChanged || export.DataChanged;
        }
    }

    private void ApplyDialogueWorkingMemoryRuntimeSnapshots(DialogueWorkingMemorySnapshot snapshot,
        IReadOnlySet<DialogueNodeReference> affectedNodes, bool deferAllSnapshots)
    {
        foreach ((DialogueWorkingMemoryRuntimeKey key, DialogueWorkingMemoryRuntimeSnapshot state) in snapshot.Runtimes)
        {
            if (!deferAllSnapshots && affectedNodes is { Count: > 0 } && !affectedNodes.Contains(key.Node))
            {
                continue;
            }
            if (!dialogueTimelineSegmentsByReference.TryGetValue(key.Node, out DialogueTimelineSegment segment)
                || !dialogueSceneShopRuntimeCache.TryGetValue(segment,
                    out Dictionary<string, DialogueSegmentRuntime> variants)
                || !variants.TryGetValue(key.VariantKey, out DialogueSegmentRuntime runtime))
            {
                continue;
            }
            ApplyDialogueWorkingMemoryRuntimeSnapshot(runtime, state);
        }
        deferredDialogueWorkingMemoryRuntimeSnapshots = deferAllSnapshots
                                                        || dialogueRuntimeCache.Count
                                                        < dialogueTimelineSegments.Count
            ? snapshot.Runtimes
            : null;
    }

    private static void ApplyDialogueWorkingMemoryRuntimeSnapshot(DialogueSegmentRuntime runtime,
        DialogueWorkingMemoryRuntimeSnapshot state)
    {
        runtime.HasPendingPreviewChanges = state.HasPendingPreviewChanges;
        runtime.HasPendingPackageChanges = state.HasPendingPackageChanges;
        runtime.ActorOriginOverrides.Clear();
        foreach ((string actorTag, CameraOrigin origin) in state.ActorOriginOverrides)
        {
            runtime.ActorOriginOverrides[actorTag] = origin;
        }

        foreach (CurveEditor3DModel model in runtime.TrackMoves.Select(option => option.Model)
                     .Where(model => model?.Export is not null).Distinct())
        {
            if (state.TrackModels.TryGetValue(model.Export.UIndex, out CurveEditor3DModelSnapshot modelState))
            {
                model.LoadCacheSnapshot(model.Export, modelState);
            }
        }
        foreach (CurveEditor3DFovModel model in runtime.TrackMoves.Select(option => option.FovModel)
                     .Where(model => model?.Export is not null).Distinct())
        {
            if (state.FovModels.TryGetValue(model.Export.UIndex, out CurveEditor3DFovModelSnapshot modelState))
            {
                model.LoadCacheSnapshot(model.Export, modelState);
            }
        }

        runtime.ActorTrackAssignments.Clear();
        foreach ((string actorTag, (int trackUIndex, int groupUIndex)) in state.ActorTrackAssignments)
        {
            TrackMovePlaybackOption assignment = runtime.TrackMoves.FirstOrDefault(option =>
                option.TrackMove?.UIndex == trackUIndex
                && (groupUIndex == 0 || option.Group?.UIndex == groupUIndex));
            if (assignment is not null)
            {
                runtime.ActorTrackAssignments[actorTag] = assignment;
            }
        }
        runtime.ActorGestureAssignments.Clear();
        foreach ((string actorTag, (int trackUIndex, int groupUIndex)) in state.ActorGestureAssignments)
        {
            GestureTrackOption assignment = runtime.GestureTracks.FirstOrDefault(option =>
                option.Track?.UIndex == trackUIndex
                && (groupUIndex == 0 || option.Group?.UIndex == groupUIndex));
            if (assignment is not null)
            {
                runtime.ActorGestureAssignments[actorTag] = assignment;
            }
        }
    }

    private void MarkDialogueWorkingMemoryDerivedSnapshotsDirty(
        IReadOnlySet<DialogueNodeReference> affectedNodes)
    {
        if (affectedNodes is not { Count: > 0 })
        {
            return;
        }
        foreach (DialogueTimelineSegment segment in dialogueTimelineSegments)
        {
            for (DialogueTimelineSegment current = segment; current is not null; current = current.Parent)
            {
                if (affectedNodes.Contains(current.Reference))
                {
                    pendingDialogueWorkingMemoryDerivedRefreshes.Add(segment);
                    break;
                }
            }
        }
    }

    private void RestoreDialogueWorkingMemoryPendingRefreshes(DialogueWorkingMemorySnapshot snapshot)
    {
        pendingDialogueWorkingPackageNodeRefreshes.Clear();
        foreach ((DialogueNodeReference reference, IReadOnlySet<int> changedExports) in snapshot.PendingNodeRefreshes)
        {
            if (dialogueTimelineSegmentsByReference.TryGetValue(reference, out DialogueTimelineSegment segment))
            {
                pendingDialogueWorkingPackageNodeRefreshes[segment] = changedExports.ToHashSet();
            }
        }
    }

    private void QueueDialogueWorkingMemoryRefreshForExports(IReadOnlySet<int> changedExportIndexes)
    {
        foreach (int exportIndex in changedExportIndexes)
        {
            if (!dialoguePreviewWorkingPackage.TryGetUExport(exportIndex, out ExportEntry changedExport))
            {
                continue;
            }

            bool queuedNode = false;
            foreach (DialogueTimelineSegment segment in dialogueTimelineSegments)
            {
                if (!GetDialogueNodeInterpDatas(segment.Node).Any(interpData =>
                        changedExport == interpData || changedExport.IsDescendantOf(interpData)))
                {
                    continue;
                }

                if (!pendingDialogueWorkingPackageNodeRefreshes.TryGetValue(segment,
                        out HashSet<int> pendingExports))
                {
                    pendingExports = [];
                    pendingDialogueWorkingPackageNodeRefreshes[segment] = pendingExports;
                }
                pendingExports.Add(exportIndex);
                queuedNode = true;
            }

            if (!queuedNode && activeDialogueTimelineSegment is not null)
            {
                if (!pendingDialogueWorkingPackageNodeRefreshes.TryGetValue(activeDialogueTimelineSegment,
                        out HashSet<int> pendingExports))
                {
                    pendingExports = [];
                    pendingDialogueWorkingPackageNodeRefreshes[activeDialogueTimelineSegment] = pendingExports;
                }
                pendingExports.Add(exportIndex);
            }
        }
    }

    private void DialoguePackageEditor_PropertyChanged(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PackageEditorWindow.IsBusy)
            && ReferenceEquals(sender, dialoguePackageEditor)
            && dialoguePackageEditor.IsBusy == false)
        {
            foreach (IMEPackage replacedPackage in dialoguePackagesAwaitingTreeReplacement)
            {
                replacedPackage.Dispose();
            }
            dialoguePackagesAwaitingTreeReplacement.Clear();
            NavigateDialoguePackageEditorToActiveNode();
            UpdateDialogueWorkingMemoryHistoryButtons();
        }
    }

    private void DialoguePreviewLeftTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, DialoguePreviewLeftTabs))
        {
            return;
        }

        bool packageEditorSelected = ReferenceEquals(DialoguePreviewLeftTabs.SelectedItem,
            DialoguePackageEditorTab);
        DialoguePreviewActorPanel.Width = packageEditorSelected ? 760 : 260;
        if (!packageEditorSelected || dialoguePackageEditor is null)
        {
            return;
        }

        PauseDialogueTimeline();
        NavigateDialoguePackageEditorToActiveNode();
    }

    private void NavigateDialoguePackageEditorToActiveNode()
    {
        if (dialoguePackageEditor?.Pcc is null || dialoguePackageEditor.IsBusy
                                                 || activeDialogueTimelineSegment is null)
        {
            return;
        }

        ExportEntry interpData = MapDialogueExportToWorkingPackage(activeDialogueTimelineSegment.Node.InterpData);
        int? scopedInterpDataUIndex = interpData?.FileRef == dialoguePreviewWorkingPackage
            ? interpData.UIndex
            : null;
        List<TreeViewEntry> scopedRoots = dialoguePackageEditor.AllTreeViewNodesX
            .SelectMany(root => root.FlattenTree())
            .Where(node => node.Entry is ExportEntry export && export.UIndex == scopedInterpDataUIndex)
            .ToList();
        if (scopedRoots.Count == 0)
        {
            // Keep the currently displayed embedded tree while Package Editor applies batched
            // updates or constructs a replacement package tree in the background.
            return;
        }
        HashSet<int> scopedUIndexes = scopedRoots
            .SelectMany(root => root.FlattenTree())
            .Select(node => node.UIndex)
            .ToHashSet();
        int? preferredSelection = dialoguePackageEditor.SelectedItem is { } selected
                                  && scopedUIndexes.Contains(selected.UIndex)
            ? selected.UIndex
            : scopedRoots.FirstOrDefault()?.UIndex;
        dialoguePackageEditor.SetEmbeddedTreeScope(scopedRoots, preferredSelection);
    }

    private void QueueDialoguePackageEditorScopeRefresh()
    {
        if (dialoguePackageEditor is not null)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle,
                new Action(NavigateDialoguePackageEditorToActiveNode));
        }
    }

    private void BuildDialogueTimeline(DialogueNodeExtended startNode)
    {
        dialogueTimelineSegments.Clear();
        dialogueTimelineGoToSegments.Clear();
        dialogueTimelineEdges.Clear();
        dialogueTimelineActivePath.Clear();
        dialogueTimelineSegmentsByReference.Clear();
        dialogueBranchOptions.Clear();
        dialogueRuntimeCache.Clear();
        dialogueSceneShopRuntimeCache.Clear();
        dialogueNodeInterpDataCache.Clear();
        dialogueResolvedExportCache.Clear();
        dialogueSceneShopChoicesBySegment.Clear();
        dialogueSceneShopChoicesByInterpData.Clear();
        activeDialogueSceneShopChoices.Clear();
        displayedDialogueSceneShopSegment = null;
        activeDialogueSegmentRuntime = null;
        dialogueTimelineStartSegment = null;
        if (dialogueNodePreview?.Conversation is not { } conversation || startNode is null)
        {
            return;
        }

        DialogueNodeReference startReference = GetDialogueNodeReference(conversation, startNode);
        dialogueTimelineStartSegment = CreateDialogueTimelineSegment(conversation, startNode, startReference, 0);
        dialogueTimelineSegments.Add(dialogueTimelineStartSegment);
        dialogueTimelineSegmentsByReference[startReference] = dialogueTimelineStartSegment;

        var pending = new Queue<DialogueTimelineSegment>();
        pending.Enqueue(dialogueTimelineStartSegment);
        int processedNodes = 0;
        while (pending.Count > 0 && processedNodes++ < 2048)
        {
            DialogueTimelineSegment source = pending.Dequeue();
            List<DialogueBranchOption> outgoing = isDialogueConversationPreview
                ? GetDialogueBranchOptions(conversation, source.Node)
                : [];
            source.BranchOptions = outgoing;
            foreach (DialogueBranchOption branch in outgoing)
            {
                branch.SourceSegment = source;
                if (!dialogueTimelineSegmentsByReference.TryGetValue(branch.TargetReference,
                        out DialogueTimelineSegment target))
                {
                    target = CreateDialogueTimelineSegment(conversation, branch.Target,
                        branch.TargetReference, source.TreeDepth + 1);
                    target.Parent = source;
                    target.IncomingBranch = branch;
                    dialogueTimelineSegmentsByReference[branch.TargetReference] = target;
                    dialogueTimelineSegments.Add(target);
                    pending.Enqueue(target);
                }
                branch.TargetSegment = target;
                dialogueTimelineEdges.Add(new DialogueTimelineEdge
                {
                    Source = source,
                    Target = target,
                    Branch = branch
                });
            }
        }

        const double horizontalSpacing = 270;
        const double verticalSpacing = 100;
        int largestColumn = 1;
        foreach (IGrouping<int, DialogueTimelineSegment> column in dialogueTimelineSegments.GroupBy(segment => segment.TreeDepth))
        {
            int row = 0;
            foreach (DialogueTimelineSegment segment in column)
            {
                segment.TreeLeft = segment.TreeDepth * horizontalSpacing;
                segment.TreeTop = row++ * verticalSpacing;
            }
            largestColumn = Math.Max(largestColumn, row);
        }

        int maxDepth = dialogueTimelineSegments.Max(segment => segment.TreeDepth);
        DialogueTimelineTreeWidth = maxDepth * horizontalSpacing + 250;
        DialogueTimelineTreeHeight = largestColumn * verticalSpacing + 2;
        RefreshDialogueTimelineGoToSegments();
        BuildDialogueSceneShopChoices();
        UpdateActiveDialogueSceneShopChoices(dialogueTimelineStartSegment);
        RefreshDialogueTimelineActivePath();
        UpdateDialogueTimelineControls();
    }

    private void BuildDialogueSceneShopChoices()
    {
        dialogueSceneShopChoicesBySegment.Clear();
        dialogueSceneShopChoicesByInterpData.Clear();
        foreach (DialogueTimelineSegment segment in dialogueTimelineSegments)
        {
            var segmentChoices = new List<DialogueSceneShopChoice>();
            foreach (ExportEntry interpData in GetDialogueNodeInterpDatas(segment.Node))
            {
                IReadOnlyList<ExportEntry> sceneGroups = GetSceneShopGroups(interpData);
                if (sceneGroups.Count == 0)
                {
                    continue;
                }

                DialogueSceneShopSelectionKey selectionKey = GetDialogueSceneShopSelectionKey(segment, interpData);
                if (!dialogueSceneShopChoicesByInterpData.TryGetValue(selectionKey,
                        out DialogueSceneShopChoice choice))
                {
                    IReadOnlyList<DialogueSceneShopOption> options = sceneGroups.Select(sceneGroup =>
                        new DialogueSceneShopOption
                        {
                            SceneGroup = sceneGroup,
                            DisplayName = GetInterpGroupName(sceneGroup),
                        }).ToArray();
                    choice = new DialogueSceneShopChoice
                    {
                        Segment = segment,
                        InterpData = interpData,
                        DisplayLabel = GetSceneShopChoiceLabel(interpData),
                        Options = options,
                        SelectedOption = dialogueSceneShopSelections.TryGetValue(selectionKey,
                            out int selectedSceneUIndex)
                            ? options.FirstOrDefault(option => option.SceneGroup.UIndex == selectedSceneUIndex)
                            : null,
                    };
                    dialogueSceneShopChoicesByInterpData[selectionKey] = choice;
                }
                segmentChoices.Add(choice);
            }
            if (segmentChoices.Count > 0)
            {
                dialogueSceneShopChoicesBySegment[segment] = segmentChoices;
            }
        }
    }

    private static string GetSceneShopChoiceLabel(ExportEntry interpData)
    {
        ExportEntry gameData = interpData?.GetChildren().OfType<ExportEntry>()
            .FirstOrDefault(child => child.IsA("SFXSceneShopGameData"));
        string[] variableNames = GetReferencedExports(gameData, "m_aNodes")
            .Where(node => node.IsA("SFXSceneShopNodeKisVarCheck"))
            .Select(node => node.GetProperty<NameProperty>("m_nmKismetBoolVarName")?.Value.Instanced)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return variableNames.Length > 0 ? string.Join(" / ", variableNames) : interpData.ObjectName.Instanced;
    }

    private void UpdateActiveDialogueSceneShopChoices(DialogueTimelineSegment segment)
    {
        if (ReferenceEquals(displayedDialogueSceneShopSegment, segment))
        {
            return;
        }

        displayedDialogueSceneShopSegment = segment;
        updatingDialogueSceneShopControls = true;
        try
        {
            activeDialogueSceneShopChoices.Clear();
            if (segment is not null
                && dialogueSceneShopChoicesBySegment.TryGetValue(segment,
                    out IReadOnlyList<DialogueSceneShopChoice> choices))
            {
                foreach (DialogueSceneShopChoice choice in choices)
                {
                    activeDialogueSceneShopChoices.Add(choice);
                }
            }
            DialogueSceneShopPanel.Visibility = activeDialogueSceneShopChoices.Count > 0
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
        finally
        {
            updatingDialogueSceneShopControls = false;
        }
    }

    private DialogueTimelineSegment CreateDialogueTimelineSegment(ConversationExtended conversation,
        DialogueNodeExtended node, DialogueNodeReference reference, int treeDepth) => new()
    {
        Node = node,
        Reference = reference,
        Duration = GetDialogueNodeTimelineDuration(node),
        ListenerLabel = conversation.Speakers.FirstOrDefault(speaker => speaker.SpeakerID == node.Listener)
                            ?.SpeakerName ?? "None",
        TreeDepth = treeDepth
    };

    private void RefreshDialogueTimelineActivePath()
    {
        dialogueTimelineActivePath.Clear();
        dialogueBranchOptions.Clear();
        foreach (DialogueTimelineSegment segment in dialogueTimelineSegments)
        {
            segment.IsOnActivePath = false;
            segment.IsAwaitingBranchChoice = false;
            segment.IsAwaitingSceneShopChoice = false;
            segment.IsAvailableBranch = false;
            foreach (DialogueBranchOption branch in segment.BranchOptions)
            {
                branch.IsSelected = dialogueBranchSelections.TryGetValue(branch.BranchKey,
                                            out DialogueNodeReference selectedReference)
                                    && branch.TargetReference == selectedReference;
            }
        }
        foreach (DialogueTimelineEdge edge in dialogueTimelineEdges)
        {
            edge.IsOnActivePath = false;
        }

        float timelineTime = 0;
        DialogueTimelineSegment current = dialogueTimelineStartSegment;
        var visited = new HashSet<DialogueNodeReference>();
        while (current is not null && visited.Add(current.Reference))
        {
            current.StartTime = timelineTime;
            current.IsOnActivePath = true;
            dialogueTimelineActivePath.Add(current);
            timelineTime += current.Duration;

            IReadOnlyList<DialogueBranchOption> outgoing = current.BranchOptions;
            if (outgoing.Count == 0)
            {
                break;
            }

            DialogueBranchOption next = outgoing.Count == 1
                ? outgoing[0]
                : outgoing.FirstOrDefault(branch => branch.IsSelected);
            if (next is null)
            {
                current.IsAwaitingBranchChoice = true;
                foreach (DialogueBranchOption branch in outgoing)
                {
                    dialogueBranchOptions.Add(branch);
                    if (branch.TargetSegment is not null)
                    {
                        branch.TargetSegment.IsAvailableBranch = true;
                    }
                }
                break;
            }

            if (dialogueTimelineEdges.FirstOrDefault(edge => ReferenceEquals(edge.Branch, next)) is { } activeEdge)
            {
                activeEdge.IsOnActivePath = true;
            }
            current = next.TargetSegment;
        }

        UpdateDialogueSceneShopAwaitingStates();
        ReprojectDialogueActivePathActorOrigins();
    }

    private bool HasUnresolvedDialogueSceneShopChoice(DialogueTimelineSegment segment) =>
        segment is not null
        && dialogueSceneShopChoicesBySegment.TryGetValue(segment,
            out IReadOnlyList<DialogueSceneShopChoice> choices)
        && choices.Any(choice => choice.SelectedOption is null);

    private DialogueTimelineSegment GetPendingDialogueSceneShopSegment() =>
        dialogueTimelineActivePath.FirstOrDefault(HasUnresolvedDialogueSceneShopChoice);

    private void UpdateDialogueSceneShopAwaitingStates()
    {
        foreach (DialogueTimelineSegment segment in dialogueTimelineSegments)
        {
            segment.IsAwaitingSceneShopChoice = false;
        }
        if (GetPendingDialogueSceneShopSegment() is { } pending)
        {
            pending.IsAwaitingSceneShopChoice = true;
        }
    }

    private static DialogueSceneShopSelectionKey GetDialogueSceneShopSelectionKey(
        DialogueTimelineSegment segment, ExportEntry interpData) =>
        new(segment.Reference, interpData.UIndex);

    private IReadOnlyList<Dictionary<int, int>> GetDialogueSceneShopSelectionVariants(
        DialogueTimelineSegment segment)
    {
        if (!dialogueSceneShopChoicesBySegment.TryGetValue(segment,
                out IReadOnlyList<DialogueSceneShopChoice> choices) || choices.Count == 0)
        {
            return [new Dictionary<int, int>()];
        }

        return ExpandDialogueSceneShopSelectionVariants(choices
            .DistinctBy(choice => choice.InterpData.UIndex)
            .Select(choice => (choice.InterpData.UIndex,
                (IReadOnlyList<int>)choice.Options.Select(option => option.SceneGroup.UIndex).ToArray())));
    }

    internal static IReadOnlyList<Dictionary<int, int>> ExpandDialogueSceneShopSelectionVariants(
        IEnumerable<(int InterpDataUIndex, IReadOnlyList<int> SceneGroupUIndexes)> choices)
    {
        var variants = new List<Dictionary<int, int>> { new() };
        foreach ((int interpDataUIndex, IReadOnlyList<int> sceneGroupUIndexes) in choices)
        {
            variants = variants.SelectMany(existing => sceneGroupUIndexes.Select(sceneGroupUIndex =>
            {
                var variant = new Dictionary<int, int>(existing)
                {
                    [interpDataUIndex] = sceneGroupUIndex,
                };
                return variant;
            })).ToList();
        }
        return variants;
    }

    private static string GetDialogueSceneShopRuntimeKey(IEnumerable<KeyValuePair<int, int>> selections) =>
        string.Join("|", selections.OrderBy(pair => pair.Key)
            .Select(pair => $"{pair.Key}:{pair.Value}"));

    private static Dictionary<int, int> ParseDialogueSceneShopRuntimeKey(string key) =>
        string.IsNullOrEmpty(key)
            ? []
            : key.Split('|').Select(part => part.Split(':'))
                .ToDictionary(parts => int.Parse(parts[0], CultureInfo.InvariantCulture),
                    parts => int.Parse(parts[1], CultureInfo.InvariantCulture));

    private string GetDialogueSceneShopRuntimeKey(DialogueTimelineSegment segment)
        => GetDialogueSceneShopRuntimeKey(segment, dialogueSceneShopSelections);

    private string GetDialogueSceneShopRuntimeKey(DialogueTimelineSegment segment,
        IReadOnlyDictionary<DialogueSceneShopSelectionKey, int> activeSelections)
    {
        if (!dialogueSceneShopChoicesBySegment.TryGetValue(segment,
                out IReadOnlyList<DialogueSceneShopChoice> choices) || choices.Count == 0)
        {
            return string.Empty;
        }

        var selections = new Dictionary<int, int>();
        foreach (DialogueSceneShopChoice choice in choices.DistinctBy(choice => choice.InterpData.UIndex))
        {
            if (!activeSelections.TryGetValue(
                    GetDialogueSceneShopSelectionKey(segment, choice.InterpData), out int sceneUIndex))
            {
                return null;
            }
            selections[choice.InterpData.UIndex] = sceneUIndex;
        }
        return GetDialogueSceneShopRuntimeKey(selections);
    }

    private bool SelectCachedDialogueSceneShopRuntime(DialogueTimelineSegment segment)
    {
        if (!EnsureDialogueRuntimeCached(segment))
        {
            return false;
        }
        string key = GetDialogueSceneShopRuntimeKey(segment);
        if (key is null)
        {
            return false;
        }
        if (!dialogueSceneShopRuntimeCache.TryGetValue(segment,
                out Dictionary<string, DialogueSegmentRuntime> variants))
        {
            variants = new Dictionary<string, DialogueSegmentRuntime>(StringComparer.Ordinal);
            dialogueSceneShopRuntimeCache[segment] = variants;
        }
        if (!variants.TryGetValue(key, out DialogueSegmentRuntime runtime))
        {
            // Lazily construct only the selected SceneShop variant on demand (no upfront combinatorial cache).
            bool previousPackageEditSuppression = suppressDialoguePackageEditTracking;
            bool previousCacheEditSuppression = suppressDialogueCacheEditTracking;
            bool previousTimelineLoading = loadingDialogueTimelineSegment;
            try
            {
                suppressDialoguePackageEditTracking = true;
                suppressDialogueCacheEditTracking = true;
                loadingDialogueTimelineSegment = true;
                runtime = BuildDialogueSegmentRuntime(segment);
                variants[key] = runtime;
            }
            finally
            {
                loadingDialogueTimelineSegment = previousTimelineLoading;
                suppressDialogueCacheEditTracking = previousCacheEditSuppression;
                suppressDialoguePackageEditTracking = previousPackageEditSuppression;
            }
        }

        dialogueRuntimeCache[segment] = runtime;
        return true;
    }

    private bool ClearDialogueSceneShopSelectionsFrom(DialogueTimelineSegment segment)
    {
        if (segment is null)
        {
            return false;
        }

        bool changed = false;
        var pending = new Queue<DialogueTimelineSegment>();
        var visited = new HashSet<DialogueNodeReference>();
        var clearedChoices = new HashSet<DialogueSceneShopChoice>();
        pending.Enqueue(segment);
        while (pending.Count > 0)
        {
            DialogueTimelineSegment current = pending.Dequeue();
            if (!visited.Add(current.Reference))
            {
                continue;
            }
            if (dialogueSceneShopChoicesBySegment.TryGetValue(current,
                    out IReadOnlyList<DialogueSceneShopChoice> choices))
            {
                foreach (DialogueSceneShopChoice choice in choices.Where(clearedChoices.Add))
                {
                    changed |= dialogueSceneShopSelections.Remove(
                        GetDialogueSceneShopSelectionKey(current, choice.InterpData));
                    updatingDialogueSceneShopControls = true;
                    try
                    {
                        choice.SelectedOption = null;
                    }
                    finally
                    {
                        updatingDialogueSceneShopControls = false;
                    }
                }
            }
            foreach (DialogueBranchOption branch in current.BranchOptions)
            {
                if (branch.TargetSegment is not null)
                {
                    pending.Enqueue(branch.TargetSegment);
                }
            }
        }

        if (changed)
        {
            UpdateDialogueSceneShopAwaitingStates();
        }
        return changed;
    }

    internal static float ResolveDialogueTimelineEndForSceneShop(float authoredEnd,
        IEnumerable<float> unresolvedSceneStartTimes) =>
        MathF.Min(authoredEnd, unresolvedSceneStartTimes.DefaultIfEmpty(authoredEnd).Min());

    private bool SelectDialogueTimelinePathTo(DialogueTimelineSegment target)
    {
        if (target is null || dialogueTimelineStartSegment is null)
        {
            return false;
        }

        DialogueBranchOption availableChoice = dialogueBranchOptions.FirstOrDefault(branch =>
            ReferenceEquals(branch.TargetSegment, target));
        List<DialogueBranchOption> path = availableChoice is null
            ? FindDialogueTimelinePath(target)
            : FindDialogueTimelinePath(availableChoice.SourceSegment) is { } sourcePath
                ? [.. sourcePath, availableChoice]
                : null;
        if (path is null)
        {
            return false;
        }

        bool changed = false;
        foreach (DialogueBranchOption branch in path)
        {
            if (branch.Source is null || branch.TargetReference is null)
            {
                continue;
            }
            if (branch.SourceSegment?.BranchOptions.Count > 1
                && (!dialogueBranchSelections.TryGetValue(branch.BranchKey, out DialogueNodeReference selected)
                    || selected != branch.TargetReference))
            {
                dialogueBranchSelections[branch.BranchKey] = branch.TargetReference;
                changed = true;
            }
        }

        if (changed)
        {
            RefreshDialogueTimelineActivePath();
        }
        return dialogueTimelineActivePath.Contains(target);
    }

    private List<DialogueBranchOption> FindDialogueTimelinePath(DialogueTimelineSegment target)
    {
        var pending = new Queue<(DialogueTimelineSegment Segment, List<DialogueBranchOption> Path)>();
        var visited = new HashSet<DialogueNodeReference>();
        pending.Enqueue((dialogueTimelineStartSegment, []));
        while (pending.Count > 0)
        {
            (DialogueTimelineSegment segment, List<DialogueBranchOption> path) = pending.Dequeue();
            if (!visited.Add(segment.Reference))
            {
                continue;
            }
            if (ReferenceEquals(segment, target))
            {
                return path;
            }
            foreach (DialogueBranchOption branch in segment.BranchOptions)
            {
                if (branch.TargetSegment is not null)
                {
                    pending.Enqueue((branch.TargetSegment, [.. path, branch]));
                }
            }
        }
        return null;
    }

    private bool ClearDialogueBranchSelectionsFrom(DialogueTimelineSegment segment)
    {
        if (segment is null)
        {
            return false;
        }

        bool changed = false;
        var pending = new Queue<DialogueTimelineSegment>();
        var visited = new HashSet<DialogueNodeReference>();
        pending.Enqueue(segment);
        while (pending.Count > 0)
        {
            DialogueTimelineSegment current = pending.Dequeue();
            if (!visited.Add(current.Reference))
            {
                continue;
            }
            if (current.BranchOptions.Count > 1
                && dialogueBranchSelections.Remove(GetDialogueBranchKey(current.Reference)))
            {
                changed = true;
            }
            foreach (DialogueBranchOption branch in current.BranchOptions)
            {
                if (branch.TargetSegment is not null)
                {
                    pending.Enqueue(branch.TargetSegment);
                }
            }
        }

        if (changed)
        {
            RefreshDialogueTimelineActivePath();
        }
        return changed;
    }

    private float GetDialogueNodeTimelineDuration(DialogueNodeExtended node)
    {
        // A ConvNode can start several Interps at once, but they all run inside the dialogue
        // node's authored clock. Additional Interps contribute tracks, never more timeline time.
        float interpLength = node.InterpData?.GetProperty<FloatProperty>("InterpLength")?.Value
                             ?? node.InterpLength;
        if (interpLength > 0)
        {
            return interpLength;
        }

        IReadOnlyList<ExportEntry> interpDatas = GetDialogueNodeInterpDatas(node);
        float voStartTime = GetDialogueNodeVoStartTime(node);
        float voDuration = AudioAnalyzer.GetAudioDuration(GetDialogueNodeAudio(node));
        float lastFaceOnlyVoKeyTime = GetLastFaceOnlyVoKeyTime(interpDatas);
        return ResolveDialogueNodeFallbackDuration(interpLength, voStartTime, voDuration,
            lastFaceOnlyVoKeyTime);
    }

    internal static float ResolveDialogueNodeFallbackDuration(float interpLength, float voStartTime,
        float voDuration, float lastFaceOnlyVoKeyTime)
    {
        if (interpLength > 0)
        {
            return interpLength;
        }

        float voEndTime = MathF.Max(0, voStartTime) + MathF.Max(0, voDuration);
        float contentEndTime = MathF.Max(voEndTime, MathF.Max(0, lastFaceOnlyVoKeyTime));
        return contentEndTime > 0 ? contentEndTime + 1f : 0.1f;
    }

    internal static float GetLastFaceOnlyVoKeyTime(IEnumerable<ExportEntry> interpDatas) =>
        interpDatas.Where(interpData => interpData is not null)
            .SelectMany(GetAllInterpPlaybackGroups)
            .SelectMany(group => GetReferencedExports(group, "InterpTracks"))
            .Where(track => track.IsA("SFXInterpTrackPlayFaceOnlyVO"))
            .SelectMany(track => track.GetProperty<ArrayProperty<StructProperty>>("m_aTrackKeys")?.AsEnumerable()
                                 ?? Enumerable.Empty<StructProperty>())
            .Select(key => key.GetProp<FloatProperty>("fTime")?.Value ?? 0)
            .DefaultIfEmpty(0)
            .Max();

    private float GetDialogueNodeVoStartTime(DialogueNodeExtended node)
    {
        float[] starts = GetDialogueNodeInterpDatas(node)
            .Select(interpData => GetDialoguePreviewVoStartTime(interpData,
                GetSelectedSceneShopGroup(interpData)))
            .Where(start => start > 0)
            .ToArray();
        return starts.Length > 0 ? starts.Min() : 0;
    }

    private IReadOnlyList<ExportEntry> GetDialogueNodeInterpDatas(DialogueNodeExtended node)
    {
        if (node is null)
        {
            return [];
        }
        if (dialogueNodeInterpDataCache.TryGetValue(node, out IReadOnlyList<ExportEntry> cached))
        {
            return cached;
        }

        cached = ResolveDialogueNodeInterpDatas(ActiveDialogueActorConfiguration?.Conversation, node);
        if (dialoguePreviewWorkingPackage is not null)
        {
            cached = cached.Select(MapDialogueExportToWorkingPackage)
                .Where(export => export is not null)
                .ToArray();
        }
        dialogueNodeInterpDataCache[node] = cached;
        return cached;
    }

    private ExportEntry MapDialogueExportToWorkingPackage(ExportEntry export)
    {
        if (export is null || dialoguePreviewWorkingPackage is null
                           || export.FileRef != dialoguePreviewSourcePackage)
        {
            return export;
        }

        return dialoguePreviewWorkingPackage.TryGetUExport(export.UIndex, out ExportEntry workingExport)
            ? workingExport
            : null;
    }

    private static IReadOnlyList<ExportEntry> ResolveDialogueNodeInterpDatas(ConversationExtended conversation,
        DialogueNodeExtended node)
    {
        if (node is null)
        {
            return [];
        }

        var interpDatas = new List<ExportEntry>();
        void AddInterpData(ExportEntry interpData)
        {
            if (interpData is not null
                && interpData.ClassName == "InterpData"
                && interpDatas.All(existing => !IsSameExport(existing, interpData)))
            {
                interpDatas.Add(interpData);
            }
        }

        AddInterpData(node.InterpData);
        if (conversation?.Sequence is ExportEntry sequence)
        {
            int exportId = node.ExportID != 0
                ? node.ExportID
                : node.NodeProp?.GetProp<IntProperty>("nExportID")?.Value ?? 0;
            IEnumerable<ExportEntry> conversationEvents = GetReferencedExports(sequence, "SequenceObjects")
                .Where(sequenceObject => sequenceObject.ClassName == "BioSeqEvt_ConvNode"
                                         && sequenceObject.GetProperty<IntProperty>("m_nNodeID")?.Value == exportId);
            var pending = new Queue<(ExportEntry Export, int Depth)>(
                conversationEvents.Select(conversationEvent => (conversationEvent, 0)));
            var visited = new HashSet<int>();
            while (pending.Count > 0)
            {
                (ExportEntry current, int depth) = pending.Dequeue();
                if (current is null || depth > 16 || !visited.Add(current.UIndex))
                {
                    continue;
                }
                if (current.ClassName == "SeqAct_Interp")
                {
                    foreach (ExportEntry interpData in GetSeqActInterpDatas(current))
                    {
                        AddInterpData(interpData);
                    }
                    // Do not walk beyond this action: a later SeqAct_Interp is a separate Kismet event.
                    continue;
                }
                foreach (OutputLink output in KismetHelper.GetOutputLinksOfNode(current).SelectMany(link => link))
                {
                    if (output.LinkedOp is ExportEntry linkedExport)
                    {
                        pending.Enqueue((linkedExport, depth + 1));
                    }
                }
            }
        }

        return interpDatas.ToArray();
    }

    private static IEnumerable<ExportEntry> GetSeqActInterpDatas(ExportEntry seqActInterp)
    {
        ArrayProperty<StructProperty> variableLinks = seqActInterp?
            .GetProperty<ArrayProperty<StructProperty>>("VariableLinks");
        foreach (StructProperty variableLink in variableLinks ?? Enumerable.Empty<StructProperty>())
        {
            if (!string.Equals(variableLink.GetProp<StrProperty>("LinkDesc")?.Value, "Data",
                    StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            foreach (ObjectProperty linkedVariable in variableLink
                         .GetProp<ArrayProperty<ObjectProperty>>("LinkedVariables")
                     ?? Enumerable.Empty<ObjectProperty>())
            {
                if (seqActInterp.FileRef.TryGetUExport(linkedVariable.Value, out ExportEntry interpData)
                    && interpData.ClassName == "InterpData")
                {
                    yield return interpData;
                }
            }
        }
    }

    private static List<DialogueBranchOption> GetDialogueBranchOptions(
        ConversationExtended conversation,
        DialogueNodeExtended source)
    {
        DialogueNodeReference sourceReference = GetDialogueNodeReference(conversation, source);
        string branchKey = GetDialogueBranchKey(sourceReference);
        if (source.IsReply)
        {
            return source.NodeProp.GetProp<ArrayProperty<IntProperty>>("EntryList")?
                .Where(reference => reference.Value >= 0 && reference.Value < conversation.EntryList.Count)
                .Select(reference => conversation.EntryList[reference.Value])
                .Select(target => new DialogueBranchOption
                {
                    Source = source,
                    Target = target,
                    TargetReference = GetDialogueNodeReference(conversation, target),
                    BranchKey = branchKey
                })
                .ToList() ?? [];
        }

        return source.NodeProp.GetProp<ArrayProperty<StructProperty>>("ReplyListNew")?
            .Select(link => (Link: link, Index: link.GetProp<IntProperty>("nIndex")?.Value ?? -1))
            .Where(item => item.Index >= 0 && item.Index < conversation.ReplyList.Count)
            .Select(item => new DialogueBranchOption
            {
                Source = source,
                Target = conversation.ReplyList[item.Index],
                TargetReference = new DialogueNodeReference(true, item.Index),
                BranchKey = branchKey,
                Category = GetDialogueReplyCategoryLabel(item.Link.GetProp<EnumProperty>("Category")?.Value.Name)
            })
            .ToList() ?? [];
    }

    private static DialogueNodeReference GetDialogueNodeReference(
        ConversationExtended conversation,
        DialogueNodeExtended node)
    {
        int index = node.IsReply ? conversation.ReplyList.IndexOf(node) : conversation.EntryList.IndexOf(node);
        return index >= 0
            ? new DialogueNodeReference(node.IsReply, index)
            : throw new InvalidOperationException("The dialogue node is not part of the selected BioConversation.");
    }

    private static string GetDialogueBranchKey(DialogueNodeReference reference) =>
        $"{(reference.IsReply ? 'R' : 'E')}:{reference.Index}";

    private static string GetDialogueReplyCategoryLabel(string category) => category switch
    {
        "REPLY_CATEGORY_DEFAULT" => "Default",
        "REPLY_CATEGORY_AGREE" => "Agree",
        "REPLY_CATEGORY_DISAGREE" => "Disagree",
        "REPLY_CATEGORY_FRIENDLY" => "Friendly",
        "REPLY_CATEGORY_HOSTILE" => "Hostile",
        "REPLY_CATEGORY_INVESTIGATE" => "Investigate",
        "REPLY_CATEGORY_RENEGADE_INTERRUPT" => "Renegade Interrupt",
        "REPLY_CATEGORY_PARAGON_INTERRUPT" => "Paragon Interrupt",
        _ => category
    };

    private static float GetDialoguePreviewVoStartTime(ExportEntry interpData,
        ExportEntry selectedSceneGroup = null)
    {
        ExportEntry voTrack = GetActiveInterpGroups(interpData, selectedSceneGroup)
            .Where(group => GetCanonicalInterpGroupName(group)
                .Equals("Conversation", StringComparison.OrdinalIgnoreCase))
            .SelectMany(group => GetReferencedExports(group, "InterpTracks"))
            .FirstOrDefault(track => track.ClassName == "BioEvtSysTrackVOElements");
        return voTrack?.GetProperty<ArrayProperty<StructProperty>>("m_aTrackKeys")
                   ?.FirstOrDefault()?.GetProp<FloatProperty>("fTime")?.Value ?? 0;
    }

    public static IReadOnlyList<DialoguePreviewRecentLevelSet> GetDialoguePreviewRecentLevelSets() =>
        LoadRecentSets().Select(set => new DialoguePreviewRecentLevelSet(set.DisplayName, set.FilePaths.ToArray()))
            .ToArray();

    internal static IReadOnlyList<string> GetDialoguePreviewActorTags(ConversationExtended conversation) =>
        GetDialoguePreviewActorIdentities(conversation).Select(identity => identity.ActorTag).ToArray();

    internal static IReadOnlyList<DialoguePreviewActorIdentity> GetDialoguePreviewActorIdentities(
        ConversationExtended conversation) => conversation is null
        ? []
        : GetDialoguePreviewActorIdentities(conversation, conversation.EntryList.Concat(conversation.ReplyList));

    internal static IReadOnlyList<DialoguePreviewActorIdentity> GetDialoguePreviewActorIdentities(
        ConversationExtended conversation, IEnumerable<DialogueNodeExtended> nodes)
    {
        if (conversation is null)
        {
            return [];
        }

        ExportEntry[] interpDatas = (nodes ?? [])
            .SelectMany(node => ResolveDialogueNodeInterpDatas(conversation, node))
            .DistinctBy(interp => (interp.FileRef, interp.UIndex))
            .ToArray();
        ExportEntry[] interpGroups = interpDatas.SelectMany(interpData =>
                GetReferencedExports(interpData, "InterpGroups"))
            .DistinctBy(group => (group.FileRef, group.UIndex))
            .ToArray();
        var cameraGroupNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ExportEntry directorTrack in interpDatas
                     .SelectMany(GetAllInterpPlaybackGroups)
                     .SelectMany(group => GetReferencedExports(group, "InterpTracks"))
                     .Where(track => track.ClassName == "InterpTrackDirector"))
        {
            foreach (StructProperty cut in directorTrack.GetProperty<ArrayProperty<StructProperty>>("CutTrack")
                         ?? Enumerable.Empty<StructProperty>())
            {
                string target = cut.GetProp<NameProperty>("TargetCamGroup")?.Value.Instanced;
                if (!string.IsNullOrWhiteSpace(target)) cameraGroupNames.Add(target);
            }
        }
        foreach (ExportEntry group in interpGroups)
        {
            ExportEntry[] tracks = GetReferencedExports(group, "InterpTracks").ToArray();
            string groupName = GetInterpGroupName(group);
            bool hasFovTrack = tracks.Any(IsDialogueFovTrack);
            if (IsDialogueCameraName(groupName) || hasFovTrack)
            {
                cameraGroupNames.Add(groupName);
            }
        }
        var candidates = new List<(string Tag, HashSet<string> Aliases)>();
        void Add(string tag, params string[] aliases)
        {
            if (ShouldCreateDialogueActor(tag, cameraGroupNames))
            {
                var identityAliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { tag };
                identityAliases.UnionWith(aliases.Where(alias => ShouldCreateDialogueActor(alias,
                    cameraGroupNames)));
                candidates.Add((tag, identityAliases));
            }
        }

        // Player is a required preview actor even when a malformed conversation omits its
        // synthetic speaker entry. Camera groups are allowed to follow Player; that attachment
        // must not turn Player itself into a camera actor.
        Add("Player");
        foreach (SpeakerExtended speaker in conversation.Speakers)
        {
            Add(speaker.SpeakerName);
        }

        foreach (ExportEntry interpData in interpDatas)
        {
            foreach (ExportEntry group in GetReferencedExports(interpData, "InterpGroups"))
            {
                ExportEntry[] tracks = GetReferencedExports(group, "InterpTracks").ToArray();
                string groupName = GetInterpGroupName(group);
                bool hasFovTrack = tracks.Any(IsDialogueFovTrack);
                bool reservedGroup = groupName.Equals("Conversation", StringComparison.OrdinalIgnoreCase)
                                     || groupName.Equals("Director", StringComparison.OrdinalIgnoreCase)
                                     || tracks.Any(track => track.IsA("InterpTrackDirector"));
                bool cameraGroup = reservedGroup || hasFovTrack || IsDialogueCameraName(groupName)
                                   || cameraGroupNames.Contains(groupName);
                if (cameraGroup || tracks.Length == 0)
                {
                    continue;
                }

                string groupActor = group.GetProperty<NameProperty>("m_nmSFXFindActor")?.Value.Instanced;
                string[] trackActors = tracks.SelectMany(track => new[]
                    {
                        track.GetProperty<NameProperty>("m_nmSFXFindActor")?.Value.Instanced,
                        track.GetProperty<NameProperty>("m_nmFindActor")?.Value.Instanced,
                    })
                    .Where(tag => !string.IsNullOrWhiteSpace(tag) && !tag.Equals("None",
                        StringComparison.OrdinalIgnoreCase))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                foreach (DialoguePreviewActorIdentity groupIdentity in GetDialogueGroupActorIdentities(
                             groupName, groupActor, trackActors, cameraGroupNames))
                {
                    Add(groupIdentity.ActorTag, groupIdentity.Aliases.ToArray());
                }
            }
        }

        var identities = new List<DialoguePreviewActorIdentity>();
        foreach ((string tag, HashSet<string> aliases) in candidates)
        {
            DialoguePreviewActorIdentity[] matches = identities
                .Where(identity => identity.Aliases.Any(aliases.Contains))
                .ToArray();
            if (matches.Length == 0)
            {
                identities.Add(new DialoguePreviewActorIdentity(tag, aliases.ToArray()));
                continue;
            }
            foreach (DialoguePreviewActorIdentity match in matches)
            {
                aliases.UnionWith(match.Aliases);
                identities.Remove(match);
            }
            string preferredTag = aliases.OrderBy(GetDialogueActorIdentityPriority)
                .ThenBy(alias => alias, StringComparer.OrdinalIgnoreCase)
                .First();
            identities.Add(new DialoguePreviewActorIdentity(preferredTag, aliases.ToArray()));
        }
        return identities;
    }

    internal static IReadOnlyList<DialoguePreviewActorIdentity> GetDialogueGroupActorIdentities(
        string groupName, string groupActor, IEnumerable<string> trackActors,
        IReadOnlySet<string> directorCameraGroups = null)
    {
        var identities = new List<DialoguePreviewActorIdentity>();
        string authoritativeGroupActor = ShouldCreateDialogueActor(groupActor, directorCameraGroups)
            ? groupActor
            : null;
        if (authoritativeGroupActor is not null)
        {
            string[] aliases = ShouldCreateDialogueActor(groupName, directorCameraGroups)
                ? [authoritativeGroupActor, groupName]
                : [authoritativeGroupActor];
            identities.Add(new DialoguePreviewActorIdentity(authoritativeGroupActor,
                aliases.Distinct(StringComparer.OrdinalIgnoreCase).ToArray()));
        }

        foreach (string trackActor in trackActors ?? [])
        {
            if (!ShouldCreateDialogueActor(trackActor, directorCameraGroups)
                || trackActor.Equals(authoritativeGroupActor, StringComparison.OrdinalIgnoreCase)
                || identities.Any(identity => identity.ActorTag.Equals(trackActor,
                    StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }
            // Tracks in one Matinee group can target several different actors. Those targets are
            // distinct identities; only m_nmSFXFindActor on the group establishes a group-name alias.
            identities.Add(new DialoguePreviewActorIdentity(trackActor, [trackActor]));
        }
        return identities;
    }

    private static readonly IReadOnlyList<string> DialoguePreviewLe1HenchmanTags =
        new ReadOnlyCollection<string>(
    [
        "hench_humanmale",
        "hench_humanfemale",
        "hench_turian",
        "hench_asari",
        "hench_quarian",
        "hench_krogan",
        "hench_jenkins",
    ]);

    private static readonly IReadOnlyList<string> DialoguePreviewMe2HenchmanTags =
        new ReadOnlyCollection<string>(
    [
        "hench_professor",
        "hench_vixen",
        "hench_leading",
        "hench_mystic",
        "hench_thief",
        "hench_veteran",
        "hench_grunt",
        "hench_geth",
        "hench_liara",
        "hench_garrus",
        "hench_assassin",
        "hench_convict",
        "hench_kenson",
    ]);

    private static readonly IReadOnlyList<string> DialoguePreviewMe3HenchmanTags =
        new ReadOnlyCollection<string>(
    [
        "hench_liara",
        "hench_ashley",
        "hench_kaidan",
        "hench_marine",
        "hench_edi",
        "hench_garrus",
        "hench_tali",
        "hench_prothean",
        "hench_miranda",
        "hench_jack",
        "hench_wrex",
        "hench_grunt",
        "hench_aria",
        "hench_nyreen",
        "hench_samara",
        "hench_zaeed",
        "hench_kasumi",
        "hench_jacob",
    ]);

    public static IReadOnlyList<string> GetDialoguePreviewHenchmanTags() =>
        DialoguePreviewMe3HenchmanTags;

    public static IReadOnlyList<string> GetDialoguePreviewHenchmanTags(MEGame game) => game switch
    {
        MEGame.LE1 => DialoguePreviewLe1HenchmanTags,
        _ when game.IsGame2() => DialoguePreviewMe2HenchmanTags,
        _ => DialoguePreviewMe3HenchmanTags,
    };

    internal static bool IsDialoguePreviewHenchmanTag(string actorTag) =>
        DialoguePreviewLe1HenchmanTags.Contains(actorTag, StringComparer.OrdinalIgnoreCase)
        || DialoguePreviewMe2HenchmanTags.Contains(actorTag, StringComparer.OrdinalIgnoreCase)
        || DialoguePreviewMe3HenchmanTags.Contains(actorTag, StringComparer.OrdinalIgnoreCase);

    internal static IReadOnlyList<DialogueNodeExtended> GetDialoguePreviewNodes(
        ConversationExtended conversation, DialogueNodeExtended startNode, bool conversationPreview)
    {
        if (conversation is null || startNode is null)
        {
            return [];
        }
        if (!conversationPreview)
        {
            return [startNode];
        }

        var result = new List<DialogueNodeExtended>();
        var pending = new Queue<DialogueNodeExtended>();
        var visited = new HashSet<(bool IsReply, int Index)>();
        pending.Enqueue(startNode);
        while (pending.Count > 0 && visited.Count < 2048)
        {
            DialogueNodeExtended node = pending.Dequeue();
            int index = node.IsReply ? conversation.ReplyList.IndexOf(node) : conversation.EntryList.IndexOf(node);
            if (index < 0 || !visited.Add((node.IsReply, index)))
            {
                continue;
            }
            result.Add(node);
            if (node.IsReply)
            {
                foreach (IntProperty reference in node.NodeProp.GetProp<ArrayProperty<IntProperty>>("EntryList")
                             ?? Enumerable.Empty<IntProperty>())
                {
                    if (reference.Value >= 0 && reference.Value < conversation.EntryList.Count)
                    {
                        pending.Enqueue(conversation.EntryList[reference.Value]);
                    }
                }
            }
            else
            {
                foreach (StructProperty link in node.NodeProp.GetProp<ArrayProperty<StructProperty>>("ReplyListNew")
                             ?? Enumerable.Empty<StructProperty>())
                {
                    int replyIndex = link.GetProp<IntProperty>("nIndex")?.Value ?? -1;
                    if (replyIndex >= 0 && replyIndex < conversation.ReplyList.Count)
                    {
                        pending.Enqueue(conversation.ReplyList[replyIndex]);
                    }
                }
            }
        }
        return result;
    }

    internal static IReadOnlyList<DialogueNodePreviewActor> BuildDialoguePreviewActors(
        ConversationExtended conversation, DialogueNodeExtended startNode,
        StageConversationContext stageContext, IReadOnlyDictionary<string, string> henchmanAssignments,
        bool conversationPreview)
    {
        IReadOnlyList<DialogueNodeExtended> previewNodes = GetDialoguePreviewNodes(
            conversation, startNode, conversationPreview);
        IReadOnlyList<DialoguePreviewActorIdentity> actorIdentities = MergeDialoguePreviewActorIdentities(
            ApplyDialoguePreviewHenchmanAssignments(
                GetDialoguePreviewActorIdentities(conversation, previewNodes), henchmanAssignments),
            stageContext.ActorOrigins);
        string[] actorTags = actorIdentities.Select(identity => identity.ActorTag).ToArray();
        var actorOrigins = new Dictionary<string, CameraOrigin>(StringComparer.OrdinalIgnoreCase);
        var context = new CameraActorAnchorContext(conversation, startNode, actorTags);
        ActorSceneStatePath bestPath = CameraActorSceneStateResolver.ResolvePaths(context, actorTags,
                stageContext.StageOrigin)
            .OrderByDescending(path => actorTags.Count(path.ActorTransforms.ContainsKey))
            .ThenBy(path => path.PathId, StringComparer.Ordinal)
            .FirstOrDefault();
        if (bestPath is not null)
        {
            foreach ((string actorTag, ResolvedActorTransform transform) in bestPath.ActorTransforms)
            {
                actorOrigins[actorTag] = new CameraOrigin(transform.Location, transform.Rotation);
            }
        }

        return actorIdentities.Select((identity, index) =>
        {
            bool isHenchman = IsDialoguePreviewHenchmanTag(identity.ActorTag);
            bool foundOrigin = false;
            CameraOrigin origin = default;
            if (isHenchman)
            {
                foundOrigin = stageContext.ActorOrigins.TryGetValue(identity.ActorTag, out origin);
                foreach (string alias in identity.Aliases)
                {
                    if (foundOrigin) break;
                    foundOrigin = stageContext.ActorOrigins.TryGetValue(alias, out origin);
                }
            }
            if (!foundOrigin)
            {
                foundOrigin = actorOrigins.TryGetValue(identity.ActorTag, out origin);
            }
            foreach (string alias in identity.Aliases)
            {
                if (foundOrigin) break;
                foundOrigin = actorOrigins.TryGetValue(alias, out origin);
            }
            if (!foundOrigin)
            {
                foundOrigin = stageContext.ActorOrigins.TryGetValue(identity.ActorTag, out origin);
            }
            foreach (string alias in identity.Aliases)
            {
                if (foundOrigin) break;
                foundOrigin = stageContext.ActorOrigins.TryGetValue(alias, out origin);
            }
            if (!foundOrigin)
            {
                origin = new CameraOrigin(stageContext.StageOrigin.Location + new Vector3(0, index * 100, 0),
                    stageContext.StageOrigin.Rotation);
            }
            return new DialogueNodePreviewActor(identity.ActorTag, origin, identity.Aliases);
        }).ToArray();
    }

    public static IReadOnlyList<DialoguePreviewHenchmanSlot> GetDialoguePreviewHenchmanSlots(
        ConversationExtended conversation, DialogueNodeExtended startNode, bool conversationPreview)
    {
        if (conversation?.Export is null || startNode is null)
        {
            return [];
        }

        IReadOnlyList<DialogueNodeExtended> nodes = GetDialoguePreviewNodes(conversation, startNode,
            conversationPreview);
        var directSlots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var nodeSlots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ExportEntry group in nodes.SelectMany(node => ResolveDialogueNodeInterpDatas(conversation, node))
                     .SelectMany(interpData => GetReferencedExports(interpData, "InterpGroups"))
                     .DistinctBy(group => (group.FileRef, group.UIndex)))
        {
            PropertyCollection groupProperties = group.GetCondensedProperties();
            string findActorMode = groupProperties.GetProp<EnumProperty>("m_eSFXFindActorMode")?.Value.Name;
            string[] actorTags = new[]
                {
                    groupProperties.GetProp<NameProperty>("m_nmSFXFindActor")?.Value.Instanced,
                    groupProperties.GetProp<NameProperty>("GroupName")?.Value.Instanced
                    ?? group.ObjectName.Instanced,
                }
                .Where(tag => !string.IsNullOrWhiteSpace(tag))
                .ToArray();
            string directSlot = actorTags.Select(GetCanonicalDialogueHenchmanSlotTag)
                .FirstOrDefault(slot => slot is not null);
            if (directSlot is not null)
            {
                // m_nmSFXFindActor is authoritative when both it and the group name are squad
                // placeholders. This prevents aliases such as Hench_Big/Hench_2 from becoming
                // duplicate assignment rows while still supporting a directly-authored Hench_1/2.
                directSlots.Add(directSlot);
            }
            foreach (string actorTag in actorTags)
            {
                if (string.Equals(findActorMode, "FindActorByNode", StringComparison.OrdinalIgnoreCase)
                    && IsDialogueNodeSlotTag(actorTag))
                {
                    nodeSlots.Add(GetCanonicalDialogueNodeSlotTag(actorTag));
                }
            }
        }

        Dictionary<string, string> resolvedNodeSlots = FindDialogueHenchmanNodeSlots(conversation, nodeSlots);
        return GetDialoguePreviewDefaultHenchmanSlots(conversation.Export.Game)
            .Concat(directSlots.Select(slot => new DialoguePreviewHenchmanSlot(slot,
                DescribeDirectDialogueHenchmanSlot(slot))))
            .Concat(resolvedNodeSlots.Select(pair => new DialoguePreviewHenchmanSlot(pair.Key, pair.Value)))
            .DistinctBy(slot => slot.SlotTag, StringComparer.OrdinalIgnoreCase)
            .OrderBy(slot => GetDialogueHenchmanSlotSortKey(slot.SlotTag))
            .ThenBy(slot => slot.SlotTag, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    internal static IReadOnlyList<DialoguePreviewHenchmanSlot> GetDialoguePreviewDefaultHenchmanSlots(
        MEGame game)
    {
        if (game is not (MEGame.LE1 or MEGame.LE2))
        {
            return [];
        }
        return
        [
            new DialoguePreviewHenchmanSlot("Hench_1", "First squadmate slot"),
            new DialoguePreviewHenchmanSlot("Hench_2", "Second squadmate slot"),
        ];
    }

    internal static IReadOnlyList<DialoguePreviewActorIdentity> ApplyDialoguePreviewHenchmanAssignments(
        IEnumerable<DialoguePreviewActorIdentity> identities,
        IReadOnlyDictionary<string, string> assignments)
    {
        var transformed = new List<DialoguePreviewActorIdentity>();
        foreach (DialoguePreviewActorIdentity identity in identities ?? [])
        {
            var aliases = new HashSet<string>(identity.Aliases ?? [], StringComparer.OrdinalIgnoreCase)
            {
                identity.ActorTag,
            };
            KeyValuePair<string, string> assignment = assignments?
                .FirstOrDefault(pair => aliases.Contains(pair.Key)) ?? default;
            bool hasAssignment = !string.IsNullOrWhiteSpace(assignment.Key)
                                 && !string.IsNullOrWhiteSpace(assignment.Value);
            string actorTag = hasAssignment ? assignment.Value : identity.ActorTag;
            if (hasAssignment)
            {
                aliases.Add(assignment.Key);
                aliases.Add(assignment.Value);
            }
            transformed.Add(new DialoguePreviewActorIdentity(actorTag, aliases.ToArray()));
        }

        var merged = new List<DialoguePreviewActorIdentity>();
        foreach (IGrouping<string, DialoguePreviewActorIdentity> actorGroup in transformed.GroupBy(
                     identity => identity.ActorTag, StringComparer.OrdinalIgnoreCase))
        {
            var aliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (DialoguePreviewActorIdentity identity in actorGroup)
            {
                aliases.UnionWith(identity.Aliases);
            }
            aliases.Add(actorGroup.Key);
            merged.Add(new DialoguePreviewActorIdentity(actorGroup.Key, aliases.ToArray()));
        }
        return merged;
    }

    private static Dictionary<string, string> FindDialogueHenchmanNodeSlots(
        ConversationExtended conversation, IReadOnlySet<string> requiredNodeSlots)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (requiredNodeSlots.Count == 0)
        {
            return result;
        }

        var inspectedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        InspectPackage(conversation.Export.FileRef);
        if (conversation.Sequence is ExportEntry sequence)
        {
            InspectPackage(sequence.FileRef);
        }

        string conversationPath = conversation.Export.FileRef.FilePath;
        string fileNameWithoutExtension = Path.GetFileNameWithoutExtension(conversationPath);
        int locIndex = fileNameWithoutExtension?.LastIndexOf("_LOC_", StringComparison.OrdinalIgnoreCase) ?? -1;
        if (locIndex > 0 && !string.IsNullOrWhiteSpace(conversationPath))
        {
            string basePath = Path.Combine(Path.GetDirectoryName(conversationPath) ?? string.Empty,
                fileNameWithoutExtension[..locIndex] + Path.GetExtension(conversationPath));
            if (File.Exists(basePath) && inspectedPaths.Add(Path.GetFullPath(basePath)))
            {
                try
                {
                    using IMEPackage package = MEPackageHandler.OpenMEPackage(basePath);
                    InspectPackage(package, trackPath: false);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                                  or InvalidDataException)
                {
                    // Squad-slot discovery is best effort. Direct Hench_Big/Hench_Small and
                    // Hench_1/Hench_2 tags still work.
                }
            }
        }
        return result;

        void InspectPackage(IMEPackage package, bool trackPath = true)
        {
            if (package is null)
            {
                return;
            }
            if (trackPath && !string.IsNullOrWhiteSpace(package.FilePath)
                          && !inspectedPaths.Add(Path.GetFullPath(package.FilePath)))
            {
                return;
            }
            foreach (ExportEntry startConversation in package.Exports.Where(export =>
                         export.ClassName is "BioSeqAct_StartConversation" or "SFXSeqAct_StartConversation"
                             or "SFXSeqAct_StartAmbientConv"))
            {
                int conversationIndex = startConversation.GetProperty<ObjectProperty>("Conv")?.Value ?? 0;
                if (package.GetEntry(conversationIndex)?.ObjectName.Instanced
                    .Equals(conversation.Export.ObjectName.Instanced, StringComparison.OrdinalIgnoreCase) != true)
                {
                    continue;
                }
                foreach (StructProperty variableLink in startConversation
                             .GetProperty<ArrayProperty<StructProperty>>("VariableLinks")
                         ?? Enumerable.Empty<StructProperty>())
                {
                    string linkDescription = variableLink.GetProp<StrProperty>("LinkDesc")?.Value;
                    string slotTag = GetCanonicalDialogueNodeSlotTag(linkDescription);
                    if (!requiredNodeSlots.Contains(slotTag))
                    {
                        continue;
                    }
                    foreach (ObjectProperty linkedVariable in variableLink
                                 .GetProp<ArrayProperty<ObjectProperty>>("LinkedVariables")
                             ?? Enumerable.Empty<ObjectProperty>())
                    {
                        if (package.TryGetUExport(linkedVariable.Value, out ExportEntry variable)
                            && variable.ClassName.EndsWith("SeqVar_Hench", StringComparison.OrdinalIgnoreCase))
                        {
                            result[slotTag] = DescribeDialogueHenchmanVariable(variable);
                            break;
                        }
                    }
                }
            }
        }
    }

    private static string DescribeDialogueHenchmanVariable(ExportEntry variable)
    {
        if (variable.GetProperty<BoolProperty>("m_bBiggest")?.Value == true)
        {
            return "Squad node (large squadmate)";
        }
        if (variable.GetProperty<BoolProperty>("m_bSmallest")?.Value == true)
        {
            return "Squad node (small squadmate)";
        }
        if (variable.GetProperty<BoolProperty>("m_bFirst")?.Value == true)
        {
            return "Squad node (first squadmate)";
        }
        if (variable.GetProperty<BoolProperty>("m_bSecond")?.Value == true)
        {
            return "Squad node (second squadmate)";
        }
        if (variable.GetProperty<ArrayProperty<NameProperty>>("m_aRealPriorities") is { Count: > 0 })
        {
            return "Squad node (priority-selected squadmate)";
        }
        return "Squad node";
    }

    internal static string GetCanonicalDialogueHenchmanSlotTag(string actorTag)
    {
        if (actorTag?.Equals("Hench_Big", StringComparison.OrdinalIgnoreCase) == true)
        {
            return "Hench_Big";
        }
        if (actorTag?.Equals("Hench_Small", StringComparison.OrdinalIgnoreCase) == true)
        {
            return "Hench_Small";
        }
        if (actorTag?.Equals("Hench_1", StringComparison.OrdinalIgnoreCase) == true)
        {
            return "Hench_1";
        }
        if (actorTag?.Equals("Hench_2", StringComparison.OrdinalIgnoreCase) == true)
        {
            return "Hench_2";
        }
        return null;
    }

    private static string DescribeDirectDialogueHenchmanSlot(string slotTag) => slotTag switch
    {
        "Hench_Big" => "Large squadmate slot",
        "Hench_Small" => "Small squadmate slot",
        "Hench_1" => "First squadmate slot",
        "Hench_2" => "Second squadmate slot",
        _ => "Squadmate slot",
    };

    private static bool IsDialogueNodeSlotTag(string actorTag) =>
        actorTag?.StartsWith("Node", StringComparison.OrdinalIgnoreCase) == true
        && int.TryParse(actorTag.AsSpan(4), out int nodeNumber) && nodeNumber > 0;

    private static string GetCanonicalDialogueNodeSlotTag(string actorTag) =>
        IsDialogueNodeSlotTag(actorTag)
            ? $"Node{int.Parse(actorTag.AsSpan(4), CultureInfo.InvariantCulture)}"
            : string.Empty;

    private static int GetDialogueHenchmanSlotSortKey(string slotTag) => slotTag switch
    {
        "Hench_Small" => 0,
        "Hench_Big" => 1,
        "Hench_1" => 2,
        "Hench_2" => 3,
        _ when IsDialogueNodeSlotTag(slotTag) => 10 + int.Parse(slotTag.AsSpan(4), CultureInfo.InvariantCulture),
        _ => int.MaxValue,
    };

    internal static bool IsDialogueCameraName(string name) =>
        name?.Contains("cam", StringComparison.OrdinalIgnoreCase) == true;

    internal static bool ShouldCreateDialogueActor(string name, IReadOnlySet<string> directorCameraGroups) =>
        !string.IsNullOrWhiteSpace(name)
        && !name.Equals("None", StringComparison.OrdinalIgnoreCase)
        && !IsDialogueCameraName(name)
        && !(directorCameraGroups?.Contains(name) ?? false);

    private static bool IsDialogueFovTrack(ExportEntry track) =>
        track?.ClassName == "InterpTrackFloatProp"
        && (track.GetProperty<NameProperty>("PropertyName")?.Value.Instanced
                .Equals("FOVAngle", StringComparison.OrdinalIgnoreCase) == true
            || track.GetProperty<StrProperty>("TrackTitle")?.Value
                .Equals("FOVAngle", StringComparison.OrdinalIgnoreCase) == true);

    internal static IReadOnlyList<DialoguePreviewActorIdentity> MergeDialoguePreviewActorIdentities(
        IEnumerable<DialoguePreviewActorIdentity> identities,
        IReadOnlyDictionary<string, CameraOrigin> actorOrigins)
    {
        var merged = new List<DialoguePreviewActorIdentity>();
        foreach (DialoguePreviewActorIdentity identity in identities ?? [])
        {
            var aliases = new HashSet<string>(identity.Aliases ?? [], StringComparer.OrdinalIgnoreCase)
            {
                identity.ActorTag,
            };
            foreach (string alias in aliases.ToArray())
            {
                if (!actorOrigins.TryGetValue(alias, out CameraOrigin aliasOrigin)) continue;
                foreach ((string authoredTag, CameraOrigin authoredOrigin) in actorOrigins)
                {
                    if (HaveEquivalentActorAliasOrigins(aliasOrigin, authoredOrigin)) aliases.Add(authoredTag);
                }
            }

            DialoguePreviewActorIdentity[] matches = merged
                .Where(existing => existing.Aliases.Any(aliases.Contains))
                .ToArray();
            foreach (DialoguePreviewActorIdentity match in matches)
            {
                aliases.UnionWith(match.Aliases);
                merged.Remove(match);
            }
            string preferredTag = aliases.OrderBy(GetDialogueActorIdentityPriority)
                .ThenBy(tag => tag, StringComparer.OrdinalIgnoreCase)
                .First();
            merged.Add(new DialoguePreviewActorIdentity(preferredTag, aliases.ToArray()));
        }
        return merged;
    }

    private static int GetDialogueActorIdentityPriority(string tag) =>
        tag.Equals("Player", StringComparison.OrdinalIgnoreCase) ? 0
        : tag.Equals("Owner", StringComparison.OrdinalIgnoreCase) ? 1
        : tag.StartsWith("Global_", StringComparison.OrdinalIgnoreCase) ? 2
        : IsDialoguePreviewHenchmanTag(tag) ? 3
        : 4;

    public static IReadOnlyList<string> GetDialoguePreviewFaceFxAssetNames(MEGame game)
    {
        string packagePath = FindDialoguePreviewFaceFxPackagePath(game);
        if (packagePath is null)
        {
            return ["SFX_HumanFemale_FaceFX", "SFX_HumanMale_FaceFX"];
        }

        using IMEPackage package = MEPackageHandler.OpenMEPackage(packagePath);
        return package.Exports
            .Where(export => export.ClassName == "FaceFXAsset"
                             && !export.IsDefaultObject
                             && (export.ObjectNameString.Equals("SFX_HumanFemale_FaceFX", StringComparison.OrdinalIgnoreCase)
                                 || export.ObjectNameString.Equals("SFX_HumanMale_FaceFX", StringComparison.OrdinalIgnoreCase)))
            .Select(export => export.ObjectNameString)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static string FindDialoguePreviewFaceFxPackagePath(MEGame game)
    {
        string cookedPath = MEDirectories.GetCookedPath(game);
        return Directory.Exists(cookedPath)
            ? Directory.EnumerateFiles(cookedPath, "BIOG_FaceFX_Assets.*", SearchOption.TopDirectoryOnly).FirstOrDefault()
            : null;
    }

    public bool IsApplyingUndoRedo => false;

    public bool ShowCollision
    {
        get => showCollision;
        set
        {
            if (SetProperty(ref showCollision, value))
            {
                SceneViewer?.MarkRenderDirty();
            }
        }
    }

    public bool ShowLightIcons
    {
        get => showLightIcons;
        set
        {
            if (SetProperty(ref showLightIcons, value))
            {
                RenderContext.ShowLightIcons = value;
                SceneViewer?.MarkRenderDirty();
            }
        }
    }

    public bool ShowFovIcons
    {
        get => showFovIcons;
        set
        {
            if (SetProperty(ref showFovIcons, value))
            {
                SceneViewer?.MarkRenderDirty();
            }
        }
    }

    public bool CameraFramingMode
    {
        get => cameraFramingMode;
        set
        {
            if (!SetProperty(ref cameraFramingMode, value))
            {
                return;
            }

            suppressTrackVisualizationForCameraPreview = false;
            SceneViewer.IsMouseInputEnabled = !value;
            if (value)
            {
                RenderContext.TransformWidget.Attach = null;
                PreviewSelectedCameraTrackValue();
            }
            else
            {
                RenderContext.TransformWidget.Attach = previewActorWidgetActive
                    ? previewActorWidgetTarget
                    : SelectedKeyframe;
            }
            SceneViewer?.MarkRenderDirty();
        }
    }

    public bool ShowVolumes
    {
        get => showVolumes;
        set
        {
            if (SetProperty(ref showVolumes, value))
            {
                SceneViewer?.MarkRenderDirty();
            }
        }
    }

    public bool ShowVolumetrics
    {
        get => showVolumetrics;
        set
        {
            if (SetProperty(ref showVolumetrics, value))
            {
                SceneViewer?.MarkRenderDirty();
            }
        }
    }

    public bool Unlit
    {
        get => unlit;
        set
        {
            if (SetProperty(ref unlit, value))
            {
                preferredLightingMode = value
                    ? ViewportLightingMode.Unlit
                    : preferredLightingMode == ViewportLightingMode.Unlit
                        ? ViewportLightingMode.Level
                        : preferredLightingMode;
                OnPropertyChanged(nameof(SelectedLightingMode));
                ApplyEffectiveLightingMode();
                if (!value)
                {
                    RequestGameShaderPreparation();
                }
                SceneViewer?.MarkRenderDirty();
            }
        }
    }

    public bool SetAlphaToBlack
    {
        get => setAlphaToBlack;
        set
        {
            if (SetProperty(ref setAlphaToBlack, value))
            {
                if (value)
                {
                    RenderContext.RenderFlags |= LevelEditorRenderContext.ShaderFlags.AlphaAsBlack;
                }
                else
                {
                    RenderContext.RenderFlags &= ~LevelEditorRenderContext.ShaderFlags.AlphaAsBlack;
                }
            }
        }
    }

    public bool ShowRedChannel
    {
        get => showRedChannel;
        set
        {
            if (SetProperty(ref showRedChannel, value))
            {
                if (value)
                {
                    RenderContext.RenderFlags |= LevelEditorRenderContext.ShaderFlags.EnableRedChannel;
                }
                else
                {
                    RenderContext.RenderFlags &= ~LevelEditorRenderContext.ShaderFlags.EnableRedChannel;
                }
            }
        }
    }

    public bool ShowGreenChannel
    {
        get => showGreenChannel;
        set
        {
            if (SetProperty(ref showGreenChannel, value))
            {
                if (value)
                {
                    RenderContext.RenderFlags |= LevelEditorRenderContext.ShaderFlags.EnableGreenChannel;
                }
                else
                {
                    RenderContext.RenderFlags &= ~LevelEditorRenderContext.ShaderFlags.EnableGreenChannel;
                }
            }
        }
    }

    public bool ShowBlueChannel
    {
        get => showBlueChannel;
        set
        {
            if (SetProperty(ref showBlueChannel, value))
            {
                if (value)
                {
                    RenderContext.RenderFlags |= LevelEditorRenderContext.ShaderFlags.EnableBlueChannel;
                }
                else
                {
                    RenderContext.RenderFlags &= ~LevelEditorRenderContext.ShaderFlags.EnableBlueChannel;
                }
            }
        }
    }

    public bool ShowAlphaChannel
    {
        get => showAlphaChannel;
        set
        {
            if (SetProperty(ref showAlphaChannel, value))
            {
                if (value)
                {
                    RenderContext.RenderFlags |= LevelEditorRenderContext.ShaderFlags.EnableAlphaChannel;
                }
                else
                {
                    RenderContext.RenderFlags &= ~LevelEditorRenderContext.ShaderFlags.EnableAlphaChannel;
                }
            }
        }
    }

    public System.Windows.Media.Color BackgroundColor
    {
        get => backgroundColor;
        set
        {
            if (SetProperty(ref backgroundColor, value))
            {
                RenderContext.BackgroundColor = value;
                SceneViewer?.MarkRenderDirty();
            }
        }
    }

    public bool UseLocalCoordsForWidget
    {
        get => RenderContext.TransformWidget.UseLocalCoords;
        set => SetProperty(ref RenderContext.TransformWidget.UseLocalCoords, value);
    }

    public string CameraPositionX
    {
        get => cameraPositionX;
        set => SetProperty(ref cameraPositionX, value);
    }

    public string CameraPositionY
    {
        get => cameraPositionY;
        set => SetProperty(ref cameraPositionY, value);
    }

    public string CameraPositionZ
    {
        get => cameraPositionZ;
        set => SetProperty(ref cameraPositionZ, value);
    }

    public string CameraRotationX
    {
        get => cameraRotationX;
        set => SetProperty(ref cameraRotationX, value);
    }

    public string CameraRotationY
    {
        get => cameraRotationY;
        set => SetProperty(ref cameraRotationY, value);
    }

    public string CameraRotationZ
    {
        get => cameraRotationZ;
        set => SetProperty(ref cameraRotationZ, value);
    }

    public float CameraPositionStep
    {
        get => cameraPositionStep;
        set => SetProperty(ref cameraPositionStep, value);
    }

    public float CameraRotationStep
    {
        get => cameraRotationStep;
        set => SetProperty(ref cameraRotationStep, value);
    }

    public ICommand ToggleTranslateCommand { get; private set; }

    public ICommand ToggleRotateCommand { get; private set; }

    public ICommand ToggleScaleCommand { get; private set; }

    public ICommand ToggleUniformScaleCommand { get; private set; }

    public ICommand ToggleLocalCoordsCommand { get; private set; }

    public ICommand DialogueTimelineGoToCommand { get; private set; }

    public IReadOnlyList<EInterpCurveMode> InterpModes { get; }

    public string CurrentExportName
    {
        get => currentExportName;
        private set => SetProperty(ref currentExportName, value);
    }

    public string SceneStatus
    {
        get => sceneStatus;
        private set => SetProperty(ref sceneStatus, value);
    }

    public string PlaybackKeyframeStatus
    {
        get => playbackKeyframeStatus;
        private set => SetProperty(ref playbackKeyframeStatus, value);
    }

    public CurveEditor3DKeyframe SelectedKeyframe
    {
        get => selectedKeyframe;
        private set
        {
            if (value is not null)
            {
                suppressTrackVisualizationForCameraPreview = false;
            }
            bool selectionChanged = SetProperty(ref selectedKeyframe, value);
            if (value is not null && selectedFovKeyframe is not null)
            {
                selectedFovKeyframe = null;
                OnPropertyChanged(nameof(SelectedFovKeyframe));
                FovKeyframeList.SelectedItem = null;
            }
            previewActorWidgetActive = false;
            SelectedKeyframeInVal = value?.Time.ToString(CultureInfo.CurrentCulture);
            SnapToKeyButton.IsEnabled = value is not null;
            SnapKeyToCursorButton.IsEnabled = value is not null;
            KeyframeList.SelectedItem = value;
            if (value is not null && (selectionChanged || !KeyframeList.IsKeyboardFocusWithin))
            {
                KeyframeList.ScrollIntoView(value);
            }
            RenderContext.TransformWidget.Attach = CameraFramingMode ? null : value;
            UpdateRotationDialIndicator();
            if (CameraFramingMode && value is not null)
            {
                PreviewSelectedCameraTrackValue();
            }
            SceneViewer?.MarkRenderDirty();
        }
    }

    public CurveEditor3DFovKeyframe SelectedFovKeyframe
    {
        get => selectedFovKeyframe;
        private set
        {
            if (value is not null)
            {
                suppressTrackVisualizationForCameraPreview = false;
            }
            bool selectionChanged = SetProperty(ref selectedFovKeyframe, value);
            if (value is not null && selectedKeyframe is not null)
            {
                selectedKeyframe = null;
                OnPropertyChanged(nameof(SelectedKeyframe));
                KeyframeList.SelectedItem = null;
                SnapToKeyButton.IsEnabled = false;
                SnapKeyToCursorButton.IsEnabled = false;
            }
            SelectedFovKeyframeInVal = value?.Time.ToString(CultureInfo.CurrentCulture);
            FovKeyframeList.SelectedItem = value;
            if (value is not null && (selectionChanged || !FovKeyframeList.IsKeyboardFocusWithin))
            {
                FovKeyframeList.ScrollIntoView(value);
            }
            previewActorWidgetActive = false;
            RenderContext.TransformWidget.Attach = CameraFramingMode || value is not null ? null : SelectedKeyframe;
            if (CameraFramingMode && value is not null)
            {
                PreviewSelectedCameraTrackValue();
            }
            SceneViewer?.MarkRenderDirty();
        }
    }

    public string SelectedKeyframeInVal
    {
        get => selectedKeyframeInVal;
        set => SetProperty(ref selectedKeyframeInVal, value);
    }

    public string SelectedFovKeyframeInVal
    {
        get => selectedFovKeyframeInVal;
        set => SetProperty(ref selectedFovKeyframeInVal, value);
    }

    public override bool CanParse(ExportEntry exportEntry)
        => (exportEntry?.ClassName == "InterpTrackMove"
            && exportEntry.GetProperty<StructProperty>("PosTrack") is not null
            && exportEntry.GetProperty<StructProperty>("EulerTrack") is not null)
           || (dialogueNodePreview is not null
               && exportEntry?.ClassName is "InterpData" or "BioConversation");

    public override void LoadExport(ExportEntry exportEntry)
    {
        bool isTrackMove = exportEntry?.ClassName == "InterpTrackMove"
                           && exportEntry.GetProperty<StructProperty>("PosTrack") is not null
                           && exportEntry.GetProperty<StructProperty>("EulerTrack") is not null;
        bool isSameExport = CurrentLoadedExport is not null
                            && CurrentLoadedExport.FileRef == exportEntry.FileRef
                            && CurrentLoadedExport.UIndex == exportEntry.UIndex;
        float? selectedKeyframeTime = isSameExport ? SelectedKeyframe?.Time : null;
        StopPlayback(false);
        UnregisterKeyframes();
        CurrentLoadedExport = exportEntry;
        if (isTrackMove)
        {
            ResolveTrackAnchorStageContext(exportEntry);
            model.Load(exportEntry);
            RefreshAvailableGestureTracks(exportEntry);
            RefreshMulticamPlaybackOptions(exportEntry);
        }
        else
        {
            ExportEntry interpData = exportEntry?.ClassName == "InterpData"
                ? exportEntry
                : dialogueNodePreview?.Node?.InterpData;
            model.Clear();
            RefreshAvailableGestureTracksForInterpData(interpData);
            RefreshMulticamPlaybackOptions(null, interpData);
        }
        if (dialogueNodePreview is null && PreviewEditorCategoryTabs.SelectedIndex == 0)
        {
            PreviewEditorCategoryTabs.SelectedIndex = 1;
        }
        if (!loadingDialogueTimelineSegment)
        {
            InitializePreviewActorLayout(exportEntry.Game);
        }
        EnsurePreviewActorTrackAssignments();
        RefreshKeyframeTrackMoveTabs();
        trajectorySamplesDirty = true;
        if (dialogueNodePreview is null && ActiveTrackMoveOption?.TrackMove is { } standaloneTrack)
        {
            tracksWithVisibleKeys.Add(GetTrackMoveEditingKey(standaloneTrack));
            ActivateSelectedTrackMove();
        }
        SelectedKeyframe = selectedKeyframeTime.HasValue && ActiveModel.Keyframes.Count > 0
            ? ActiveModel.Keyframes.MinBy(keyframe => MathF.Abs(keyframe.Time - selectedKeyframeTime.Value))
            : ActiveModel.Keyframes.FirstOrDefault();
        if (!hasSnappedInitialCamera && model.Keyframes.MinBy(keyframe => keyframe.Time) is { } earliestKeyframe)
        {
            SnapCameraToKey(earliestKeyframe);
            hasSnappedInitialCamera = true;
        }
        CurrentExportName = $"{exportEntry.UIndex}: {exportEntry.InstancedFullPath}";
        GenerateDialogueSceneActorsButton.IsEnabled = true;
        SceneStatus = $"{model.Keyframes.Count} trajectory keyframe(s); {levelPaths.Count} level backdrop file(s).";
        UpdatePlaybackButton();
        SceneViewer?.MarkRenderDirty();
        if (!loadingDialogueTimelineSegment)
        {
            _ = RestoreSessionLevelsAsync();
        }
    }

    public override void UnloadExport()
    {
        StopPlayback(false);
        UnregisterKeyframes();
        ReleaseTrackAnchorStageContext();
        model.Clear();
        trajectorySamples = [];
        trajectorySamplesDirty = false;
        PlaybackKeyframeStatus = "Not playing";
        KeyframeList.ItemsSource = null;
        SelectedKeyframe = null;
        FovKeyframeList.ItemsSource = null;
        SelectedFovKeyframe = null;
        FovTrackPanel.Visibility = Visibility.Collapsed;
        CurrentLoadedExport = null;
        CurrentExportName = null;
        GenerateDialogueSceneActorsButton.IsEnabled = false;
        previewActorGestureAssignments.Clear();
        previewActorTrackAssignments.Clear();
        availableGestureTracks.Clear();
        availableTrackMoves.Clear();
        availableExtraTrackMoves.Clear();
        availableDirectorTracks.Clear();
        characterTrackMoves.Clear();
        cameraTrackMoves.Clear();
        tracksWithVisibleKeys.Clear();
        selectedExtraTrackMove = null;
        selectedDirectorPlayback = null;
        primaryTrackMove = null;
        playExtraTrackMove = false;
        playDirectorMulticam = false;
        SetDialogueStageCameraEditorAvailability(false,
            "Available only while a dialogue preview node has a valid switch-camera stage bone.");
        UpdatePlaybackButton();
        SceneViewer?.MarkRenderDirty();
    }

    public override void PopOut()
    {
        if (CurrentLoadedExport is null)
        {
            return;
        }

        var window = new ExportLoaderHostedWindow(new CurveEditor3D(), CurrentLoadedExport)
        {
            Title = $"{CurrentLoadedExport.UIndex} {CurrentLoadedExport.InstancedFullPath}"
        };
        window.Show();
    }

    public override void Dispose()
    {
        isDisposed = true;
        SceneViewer.SetShouldRender(false);
        SavePreviewActorLayout();
        ClearPreviewActorModels();
        ClearDecompressedAnimCache();
        UnloadExport();
        CloseLevels();
        DetachEvents();
        model.Changed -= Model_Changed;
        RenderContext.UpdateScene -= UpdatePlayback;
        ThemeManager.ThemeChanged -= OnThemeChanged;
        KeyframeList.PreviewMouseRightButtonDown -= KeyframeList_PreviewMouseRightButtonDown;
        previewActorGesturePackageCache.ReleasePackages();
        dialoguePreviewFaceFxPackage?.Dispose();
        dialoguePreviewFaceFxPackage = null;
        DisposeDialoguePackageEditor();
        dialogueStageContextRefreshTimer.Stop();
        dialogueStageContextRefreshTimer.Tick -= DialogueStageContextRefreshTimer_Tick;
        if (dialogueStageCameraEditor is not null)
        {
            dialogueStageCameraEditor.StageDataChanged -= DialogueStageCameraEditor_StageDataChanged;
            dialogueStageCameraEditor.Dispose();
            dialogueStageCameraEditor = null;
            DialogueStageCameraEditorHost.Content = null;
        }
        dialogueNodePreview?.StageContext.Dispose();
        generatedDialogueActorConfiguration?.StageContext.Dispose();
        generatedDialogueActorConfiguration = null;
        if (activeShaderLoadTask is { IsCompleted: false } pendingShaderTask)
        {
            try
            {
                pendingShaderTask.Wait(TimeSpan.FromSeconds(2));
            }
            catch
            {
                // Best-effort wait so background shader load doesn't race SceneViewer.Dispose().
            }
        }
        SceneViewer.Dispose();
    }

    private void ResolveTrackAnchorStageContext(ExportEntry trackMove)
    {
        ReleaseTrackAnchorStageContext();
        if (dialogueNodePreview is not null || !HasAnchorObjectTrack(trackMove))
        {
            return;
        }

        StageBoneOriginResolver.TrySelectContext(Window.GetWindow(this), trackMove.FileRef, trackMove,
            trackAnchorConversation,
            out trackAnchorStageContext, out _);
    }

    internal void ConfigureTrackAnchorConversation(ConversationExtended conversation,
        DialogueNodeExtended dialogueNode = null)
    {
        trackAnchorConversation = conversation;
        trackAnchorDialogueNode = dialogueNode;
    }

    private async void GenerateDialogueSceneActors_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentLoadedExport is null || dialogueNodePreview is not null)
        {
            return;
        }

        GenerateDialogueSceneActorsButton.IsEnabled = false;
        StageConversationContext stageContext = null;
        try
        {
            (ConversationExtended Conversation, DialogueNodeExtended Node)? scene =
                ResolveCurrentDialogueScene();
            if (scene is null)
            {
                return;
            }

            var options = new DialoguePreviewLevelPicker(CurrentLoadedExport.Game, scene.Value.Conversation,
                scene.Value.Node, includeCache: false, requirePlayerGenderSelection: true,
                currentCamera: LevelCameraPreset.FromCamera(RenderContext.Camera))
            {
                Owner = Window.GetWindow(this),
            };
            if (options.ShowDialog() != true)
            {
                return;
            }

            ExportEntry interpData = FindOwningInterpData(CurrentLoadedExport);
            if (!StageBoneOriginResolver.TrySelectContext(Window.GetWindow(this), CurrentLoadedExport.FileRef,
                    interpData, scene.Value.Conversation, out stageContext, out string stageMessage))
            {
                MessageBox.Show(Window.GetWindow(this), stageMessage, "Conversation Stage Unavailable",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            IReadOnlyList<DialogueNodePreviewActor> actors = BuildDialoguePreviewActors(
                scene.Value.Conversation, scene.Value.Node, stageContext, options.HenchmanAssignments,
                conversationPreview: false);
            Task generation = GenerateDialogueSceneActorsAsync(scene.Value.Conversation, scene.Value.Node, actors,
                options.SelectedLevelPaths, stageContext, options.PlayerSelection,
                options.HenchmanAssignments);
            stageContext = null; // Ownership transferred to generatedDialogueActorConfiguration.
            await generation.ConfigureAwait(true);
            if (options.SelectedCameraPreset is { } cameraPreset)
            {
                ApplyLevelCameraPreset(cameraPreset);
            }
        }
        catch (Exception exception)
        {
            MessageBox.Show(Window.GetWindow(this), $"Unable to generate scene actors:\n{exception.Message}",
                "Scene Actor Generation", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            stageContext?.Dispose();
            GenerateDialogueSceneActorsButton.IsEnabled = CurrentLoadedExport is not null;
        }
    }

    private (ConversationExtended Conversation, DialogueNodeExtended Node)? ResolveCurrentDialogueScene()
    {
        ExportEntry interpData = FindOwningInterpData(CurrentLoadedExport);
        if (interpData is null)
        {
            MessageBox.Show(Window.GetWindow(this),
                "The selected TrackMove is not contained in an InterpData scene.",
                "Scene Actors Unavailable", MessageBoxButton.OK, MessageBoxImage.Information);
            return null;
        }

        if (trackAnchorConversation is not null && trackAnchorDialogueNode is not null
            && ResolveDialogueNodeInterpDatas(trackAnchorConversation, trackAnchorDialogueNode)
                .Any(candidate => IsSameExport(candidate, interpData)))
        {
            return (trackAnchorConversation, trackAnchorDialogueNode);
        }

        var conversations = new List<ConversationExtended>();
        if (trackAnchorConversation is not null)
        {
            conversations.Add(trackAnchorConversation);
        }
        conversations.AddRange(CurrentLoadedExport.FileRef.Exports
            .Where(export => export.ClassName == "BioConversation")
            .Where(export => conversations.All(existing => !IsSameExport(existing.Export, export)))
            .Select(export => new ConversationExtended(export)));

        var matches = new List<(ConversationExtended Conversation, DialogueNodeExtended Node)>();
        Exception parseError = null;
        foreach (ConversationExtended conversation in conversations)
        {
            try
            {
                if (!conversation.IsParsed)
                {
                    if (conversation.EntryList.Count == 0 && conversation.ReplyList.Count == 0)
                    {
                        conversation.LoadConversation(detailedParse: true);
                    }
                    else
                    {
                        conversation.ParseSequence();
                        conversation.DetailedParse();
                    }
                }
                matches.AddRange(conversation.EntryList.Concat(conversation.ReplyList)
                    .Where(node => ResolveDialogueNodeInterpDatas(conversation, node)
                        .Any(candidate => IsSameExport(candidate, interpData)))
                    .Select(node => (conversation, node)));
            }
            catch (Exception exception)
            {
                parseError ??= exception;
            }
        }

        matches = matches.DistinctBy(match =>
                (match.Conversation.Export.FileRef, match.Conversation.Export.UIndex,
                    match.Node.IsReply, match.Node.NodeCount))
            .ToList();
        if (matches.Count == 0)
        {
            string details = parseError is null ? string.Empty : $"\n\n{parseError.Message}";
            MessageBox.Show(Window.GetWindow(this),
                "No BioConversation dialogue node referencing this InterpData could be found."
                + details, "Scene Actors Unavailable", MessageBoxButton.OK, MessageBoxImage.Information);
            return null;
        }
        if (matches.Count == 1)
        {
            return matches[0];
        }

        var choices = new Dictionary<string, (ConversationExtended Conversation, DialogueNodeExtended Node)>(
            StringComparer.Ordinal);
        foreach ((ConversationExtended conversation, DialogueNodeExtended node) in matches)
        {
            string nodeLabel = $"{(node.IsReply ? 'R' : 'E')}{node.NodeCount}";
            string line = string.IsNullOrWhiteSpace(node.Line) || node.Line == "No data"
                ? $"StrRef {node.LineStrRef}"
                : node.Line;
            string baseLabel = $"{conversation.ConvName} - {nodeLabel}: {line}";
            string label = baseLabel;
            for (int suffix = 2; choices.ContainsKey(label); suffix++)
            {
                label = $"{baseLabel} ({suffix})";
            }
            choices[label] = (conversation, node);
        }
        string selection = StringSelectorDialog.GetValue(this,
            "Choose the dialogue node whose scene actors should be generated:",
            "Select Dialogue Scene", choices.Keys);
        return string.IsNullOrWhiteSpace(selection) ? null : choices[selection];
    }

    private async Task GenerateDialogueSceneActorsAsync(ConversationExtended conversation,
        DialogueNodeExtended node, IReadOnlyList<DialogueNodePreviewActor> actors,
        IReadOnlyList<string> selectedLevelPaths, StageConversationContext stageContext,
        DialoguePreviewPlayerSelection playerSelection,
        IReadOnlyDictionary<string, string> henchmanAssignments)
    {
        // Scene generation is a replacement operation by design: never merge with manually
        // configured or previously generated actors.
        ClearPreviewActors(releaseGeneratedConfiguration: true);
        ReleaseTrackAnchorStageContext();
        generatedDialogueActorConfiguration = new DialogueNodePreviewConfiguration(
            conversation, node, actors, selectedLevelPaths, stageContext, playerSelection,
            henchmanAssignments, CachePreset: null, NewCacheLabel: null, VoStartTime: 0);
        dialogueResolvedExportCache.Clear();
        BuildDialoguePreviewActorTagAliases(actors, stageContext);
        InitializeDialoguePreviewActors(generatedDialogueActorConfiguration);
        dialoguePreviewCameraActors.Clear();
        dialoguePreviewCameraActors.AddRange(availableTrackMoves
            .Where(IsCameraMovementTrack)
            .DistinctBy(option => (option.TrackMove.FileRef, option.TrackMove.UIndex)));
        AssignDialoguePreviewTrackMoves();
        ActorPlaybackTrackZCheckBox.IsChecked = true;
        ActorPlaybackTrackZCheckBox.IsEnabled = false;
        SetDialogueStageCameraEditorAvailability(false,
            "No active switch-camera stage bone has been resolved yet.");
        SetPreviewActorStatus($"Generating {previewActors.Count} scene actor(s)...");
        await InitializePreviewActorModelsAsync().ConfigureAwait(true);
        AssignGeneratedDialogueActorGestures(generatedDialogueActorConfiguration);
        SceneViewer.MarkRenderDirty();
    }

    private void AssignGeneratedDialogueActorGestures(DialogueNodePreviewConfiguration configuration)
    {
        previewActorGestureAssignments.Clear();
        if (configuration?.Node.IgnoreBodyGesture == true)
        {
            return;
        }
        foreach (PreviewActorConfiguration actor in previewActors)
        {
            GestureTrackOption gesture = availableGestureTracks
                .Select(option => new { Option = option, Score = GetGestureActorMatchScore(option, actor.ActorTag) })
                .Where(candidate => candidate.Score > 0)
                .OrderByDescending(candidate => candidate.Score)
                .Select(candidate => candidate.Option)
                .FirstOrDefault();
            if (gesture is not null)
            {
                previewActorGestureAssignments[actor] = gesture;
                ApplyAssignedGestureToActor(actor);
            }
        }
        PreviewActorGestureComboBox.Items.Refresh();
    }

    private static bool HasAnchorObjectTrack(ExportEntry trackMove)
    {
        if (GetTrackMoveFrame(trackMove) == EInterpTrackMoveFrame.IMF_AnchorObject)
        {
            return true;
        }

        ExportEntry interpData = FindOwningInterpData(trackMove);
        return GetReferencedExports(interpData, "InterpGroups")
            .SelectMany(group => GetReferencedExports(group, "InterpTracks"))
            .Any(track => track.ClassName == "InterpTrackMove"
                          && GetTrackMoveFrame(track) == EInterpTrackMoveFrame.IMF_AnchorObject);
    }

    private void ReleaseTrackAnchorStageContext()
    {
        trackAnchorStageContext?.Dispose();
        trackAnchorStageContext = null;
    }

    private void RefreshAvailableGestureTracks(ExportEntry trackMove) =>
        RefreshAvailableGestureTracksForInterpData(FindOwningInterpData(trackMove));

    private void RefreshAvailableGestureTracksForInterpData(ExportEntry interpData)
    {
        availableGestureTracks.Clear();
        availableGestureTracks.Add(GestureTrackOption.None);
        previewActorGestureAssignments.Clear();
        foreach (KeyValuePair<PreviewActorConfiguration, PreviewActorAnimationState> pair in previewActorAnimationStates)
        {
            if (dialogueNodePreview is not null)
            {
                pair.Value.HoldCurrentGesturePose();
            }
            else
            {
                pair.Value.Clear();
            }
            UpdatePreviewActorSkinning(pair.Key);
        }
        foreach (ExportEntry gestureTrack in FindGestureTracksInInterpData(interpData,
                     GetSelectedSceneShopGroup(interpData)))
        {
            string actor = gestureTrack.GetProperty<NameProperty>("m_nmFindActor")?.Value.Instanced ?? "None";
            PreviewActorConfiguration matchedActor = !actor.Equals("None", StringComparison.OrdinalIgnoreCase)
                ? FindPreviewActorByTag(actor)
                : null;
            string raceCode = GetRaceCodeForActor(matchedActor);
            List<GesturePreviewExportLoader.GestureAnimationItem> animations = GesturePreviewExportLoader
                .BuildAnimationTimeline(gestureTrack, previewActorGesturePackageCache, raceCode);
            List<GesturePreviewExportLoader.GestureAnimationItem> resolvedAnimations = animations
                .Where(animation => animation.AnimationExport is not null)
                .ToList();
            GesturePreviewExportLoader.GestureAnimationItem startingPose = resolvedAnimations
                .FirstOrDefault(animation => !animation.GestureIndex.HasValue);
            float? playbackDuration = dialogueNodePreview?.Node is { } node
                ? GetDialogueNodeTimelineDuration(node)
                : interpData?.GetProperty<FloatProperty>("InterpLength")?.Value;
            List<AnimationPreviewControl.AnimationTimelineClip> timeline = GesturePreviewExportLoader
                .BuildPlaybackTimelineWithBaseLayer(animations.Where(animation => animation.GestureIndex.HasValue).ToList(),
                    startingPose is not null, playbackDuration);
            string title = gestureTrack.GetProperty<StrProperty>("TrackTitle")?.Value ?? gestureTrack.ObjectName.Instanced;
            availableGestureTracks.Add(new GestureTrackOption
            {
                DisplayName = $"{title} ({actor})",
                Group = gestureTrack.Parent as ExportEntry,
                Track = gestureTrack,
                Animations = animations,
                StartingPose = startingPose,
                Timeline = timeline,
                Status = timeline.Count == 0 && startingPose is null
                    ? $"{title}: no resolved gesture animation timeline."
                    : $"{title}: {resolvedAnimations.Count} resolved animation slot(s).",
            });
        }
    }

    private void RefreshMulticamPlaybackOptions(ExportEntry trackMove, ExportEntry interpDataOverride = null)
    {
        var fovModelsByExport = new Dictionary<int, CurveEditor3DFovModel>();
        Dictionary<PreviewActorConfiguration, ExportEntry> previousActorTracks = dialogueNodePreview is null
            ? previewActorTrackAssignments
                .Where(pair => pair.Value?.TrackMove is not null)
                .ToDictionary(pair => pair.Key, pair => pair.Value.TrackMove)
            : [];
        updatingMulticamControls = true;
        primaryTrackMove = null;
        availableTrackMoves.Clear();
        availableExtraTrackMoves.Clear();
        availableExtraTrackMoves.Add(TrackMovePlaybackOption.None);
        availableDirectorTracks.Clear();
        availableDirectorTracks.Add(DirectorPlaybackOption.None);
        dialoguePreviewCameraActors.Clear();

        ExportEntry interpData = interpDataOverride ?? FindOwningInterpData(trackMove);
        if (interpData is not null)
        {
            Dictionary<string, TrackMovePlaybackOption> cameraOptionsByGroup = new(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, ExportEntry> groupsByName = new(StringComparer.OrdinalIgnoreCase);
            foreach (ExportEntry group in GetSelectedInterpGroups(interpData))
            {
                string groupName = GetInterpGroupName(group);
                groupsByName.TryAdd(groupName, group);
                foreach (ExportEntry groupTrackMove in GetReferencedExports(group, "InterpTracks")
                             .Where(track => track.ClassName == "InterpTrackMove"))
                {
                    CurveEditor3DModel trackModel = groupTrackMove == trackMove ? model : new CurveEditor3DModel();
                    if (trackModel != model)
                    {
                        trackModel.Load(groupTrackMove);
                        trackModel.Changed += Model_Changed;
                    }
                    if (trackModel.Keyframes.Count == 0)
                    {
                        continue;
                    }

                    string trackTitle = groupTrackMove.GetProperty<StrProperty>("TrackTitle")?.Value ?? groupTrackMove.ObjectName.Instanced;
                    var option = new TrackMovePlaybackOption
                    {
                        DisplayName = $"{groupName} - {trackTitle}",
                        Group = group,
                        TrackMove = groupTrackMove,
                        Model = trackModel,
                        FovModel = LoadCameraFovModel(group, fovModelsByExport),
                    };
                    availableTrackMoves.Add(option);
                    bool isCameraTrackForGroup = cameraOptionsByGroup.TryAdd(groupName, option);
                    if (isCameraTrackForGroup && groupTrackMove != trackMove)
                    {
                        availableExtraTrackMoves.Add(option);
                    }
                    else
                    {
                        primaryTrackMove = option;
                    }
                }
            }

            foreach (ExportEntry directorTrack in FindDirectorTracks(interpData,
                         GetSelectedSceneShopGroup(interpData)))
            {
                List<DirectorCameraCut> cuts = BuildDirectorCameraCuts(directorTrack, cameraOptionsByGroup,
                    groupsByName);
                if (cuts.Count == 0)
                {
                    continue;
                }

                string title = directorTrack.GetProperty<StrProperty>("TrackTitle")?.Value ?? directorTrack.ObjectName.Instanced;
                availableDirectorTracks.Add(new DirectorPlaybackOption
                {
                    DisplayName = $"{title} ({cuts.Count} cut{(cuts.Count == 1 ? string.Empty : "s")})",
                    DirectorTrack = directorTrack,
                    Cuts = cuts,
                });
            }

            if (dialogueNodePreview is not null)
            {
                HashSet<string> cameraGroupNames = availableDirectorTracks
                    .SelectMany(director => director.Cuts)
                    .Select(cut => cut.GroupName)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                HashSet<string> cameraActorTags = availableDirectorTracks
                    .SelectMany(director => director.Cuts)
                    .Select(cut => cut.CameraActorTag)
                    .Where(tag => !string.IsNullOrWhiteSpace(tag))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                cameraGroupNames.UnionWith(availableTrackMoves
                    .Where(option => IsCameraTrackGroup(option.Group, option.FovModel is not null))
                    .Select(option => GetInterpGroupName(option.Group)));
                dialoguePreviewCameraActors.AddRange(availableTrackMoves
                    .Where(option => cameraGroupNames.Contains(GetInterpGroupName(option.Group))
                                     || cameraActorTags.Contains(GetCameraActorTag(option.Group)))
                    .DistinctBy(option => option.TrackMove.UIndex));
            }
        }

        selectedExtraTrackMove = availableExtraTrackMoves.Contains(selectedExtraTrackMove) ? selectedExtraTrackMove : TrackMovePlaybackOption.None;
        selectedDirectorPlayback = availableDirectorTracks.Contains(selectedDirectorPlayback) ? selectedDirectorPlayback : DirectorPlaybackOption.None;
        ExtraTrackMoveComboBox.SelectedItem = selectedExtraTrackMove;
        DirectorTrackComboBox.SelectedItem = selectedDirectorPlayback;
        playExtraTrackMove = ExtraTrackMoveCheckBox.IsChecked == true && selectedExtraTrackMove?.TrackMove is not null;
        playDirectorMulticam = DirectorMulticamCheckBox.IsChecked == true && selectedDirectorPlayback?.Cuts.Count > 0;
        updatingMulticamControls = false;
        if (trackMove is not null)
        {
            primaryTrackMove ??= new TrackMovePlaybackOption
            {
                DisplayName = trackMove.GetProperty<StrProperty>("TrackTitle")?.Value ?? trackMove.ObjectName.Instanced,
                Group = trackMove.Parent as ExportEntry,
                TrackMove = trackMove,
                Model = model,
                FovModel = LoadCameraFovModel(trackMove.Parent as ExportEntry, fovModelsByExport),
            };
            if (availableTrackMoves.All(option => !IsSameExport(option.TrackMove, primaryTrackMove.TrackMove)))
            {
                availableTrackMoves.Insert(0, primaryTrackMove);
            }
        }
        previewActorTrackAssignments.Clear();
        foreach ((PreviewActorConfiguration actor, ExportEntry previousTrack) in previousActorTracks)
        {
            TrackMovePlaybackOption replacement = availableTrackMoves.FirstOrDefault(option =>
                IsSameExport(option.TrackMove, previousTrack));
            if (replacement is not null)
            {
                previewActorTrackAssignments[actor] = replacement;
            }
        }
        if (dialogueNodePreview is not null && previewActors.Count > 0)
        {
            AssignDialoguePreviewTrackMoves();
        }
        else
        {
            EnsurePreviewActorTrackAssignments();
        }
        RefreshKeyframeTrackMoveTabs();
    }

    private void EnsurePreviewActorTrackAssignments()
    {
        foreach (PreviewActorConfiguration removedActor in previewActorTrackAssignments.Keys
                     .Where(actor => !previewActors.Contains(actor)).ToList())
        {
            previewActorTrackAssignments.Remove(removedActor);
        }

        if (previewActors.FirstOrDefault() is { } actor1
            && !previewActorTrackAssignments.ContainsKey(actor1)
            && primaryTrackMove is not null)
        {
            previewActorTrackAssignments[actor1] = primaryTrackMove;
        }
        UpdatePreviewActorTrackAssignmentControls();
    }

    private void RefreshKeyframeTrackMoveTabs()
    {
        ExportEntry previouslySelectedCharacter =
            (CharacterTrackMoveTabs.SelectedItem as TrackMovePlaybackOption)?.TrackMove;
        ExportEntry previouslySelectedCamera =
            (CameraTrackMoveTabs.SelectedItem as TrackMovePlaybackOption)?.TrackMove;
        List<TrackMovePlaybackOption> tabs = [];
        foreach (TrackMovePlaybackOption availableTrack in availableTrackMoves)
        {
            AddDistinctTrackMove(tabs, availableTrack);
        }
        AddDistinctTrackMove(tabs, primaryTrackMove);
        AddDistinctTrackMove(tabs, selectedExtraTrackMove);
        if (selectedDirectorPlayback is not null)
        {
            foreach (TrackMovePlaybackOption camera in selectedDirectorPlayback.Cuts.Select(cut => cut.Camera))
            {
                AddDistinctTrackMove(tabs, camera);
            }
        }
        foreach (TrackMovePlaybackOption actorTrack in previewActorTrackAssignments.Values)
        {
            AddDistinctTrackMove(tabs, actorTrack);
        }

        foreach (TrackMovePlaybackOption tab in tabs)
        {
            string actorNames = string.Join(", ", previewActors
                .Where(actor => previewActorTrackAssignments.TryGetValue(actor, out TrackMovePlaybackOption assignment)
                                && IsSameExport(assignment.TrackMove, tab.TrackMove))
                .Select(actor => actor.DisplayName));
            tab.TabDisplayName = string.IsNullOrEmpty(actorNames)
                ? tab.DisplayName
                : $"{tab.DisplayName} [{actorNames}]";
        }

        TrackMovePlaybackOption[] cameras = tabs.Where(IsCameraMovementTrack).ToArray();
        TrackMovePlaybackOption[] characters = tabs.Where(tab => !IsCameraMovementTrack(tab)).ToArray();

        updatingKeyframeTrackTabs = true;
        characterTrackMoves.Clear();
        foreach (TrackMovePlaybackOption tab in characters)
        {
            characterTrackMoves.Add(tab);
        }
        cameraTrackMoves.Clear();
        foreach (TrackMovePlaybackOption tab in cameras)
        {
            cameraTrackMoves.Add(tab);
        }
        CharacterTrackMoveTabs.SelectedItem = characters.FirstOrDefault(tab =>
                                                      IsSameExport(tab.TrackMove, previouslySelectedCharacter))
                                                  ?? characters.FirstOrDefault(tab =>
                                                      IsSameExport(tab.TrackMove, primaryTrackMove?.TrackMove))
                                                  ?? characters.FirstOrDefault();
        CameraTrackMoveTabs.SelectedItem = cameras.FirstOrDefault(tab =>
                                                   IsSameExport(tab.TrackMove, previouslySelectedCamera))
                                               ?? cameras.FirstOrDefault(tab =>
                                                   IsSameExport(tab.TrackMove, primaryTrackMove?.TrackMove))
                                               ?? cameras.FirstOrDefault();
        updatingKeyframeTrackTabs = false;
        ActivateSelectedTrackMove();
    }

    private bool IsCameraMovementTrack(TrackMovePlaybackOption option) => option?.TrackMove is not null
        && (dialoguePreviewCameraActors.Any(camera => IsSameExport(camera.TrackMove, option.TrackMove))
            || availableDirectorTracks.SelectMany(director => director.Cuts)
                .Any(cut => IsSameExport(cut.Camera?.TrackMove, option.TrackMove))
            || IsCameraTrackGroup(option.Group, option.FovModel is not null));

    private static void AddDistinctTrackMove(List<TrackMovePlaybackOption> tabs, TrackMovePlaybackOption option)
    {
        if (option?.TrackMove is not null && tabs.All(tab => !IsSameExport(tab.TrackMove, option.TrackMove)))
        {
            tabs.Add(option);
        }
    }

    private static bool IsSameExport(ExportEntry left, ExportEntry right)
        => left is not null && right is not null && left.FileRef == right.FileRef && left.UIndex == right.UIndex;

    private static bool IsSameAnimationExport(ExportEntry left, ExportEntry right)
        => left is not null
           && right is not null
           && left.UIndex == right.UIndex
           && (left.FileRef == right.FileRef
               || string.Equals(left.FileRef?.FilePath, right.FileRef?.FilePath,
                   StringComparison.OrdinalIgnoreCase));

    internal static float ResolveGestureAnimationTime(float timelineTime, float clipStartTime,
        float animationStartTime, float animationEndTime, float playRate, bool loop)
    {
        float animationDuration = Math.Max(0, animationEndTime - animationStartTime);
        if (animationDuration <= 0)
        {
            return animationStartTime;
        }

        float elapsed = Math.Max(0, timelineTime - clipStartTime) * Math.Max(0.0001f, playRate);
        if (loop)
        {
            return animationStartTime + elapsed % animationDuration;
        }
        return Math.Clamp(animationStartTime + elapsed, animationStartTime, animationEndTime);
    }

    private static float? ResolveStartingPoseContinuationTime(GestureTrackOption gesture,
        DialogueGesturePoseState inheritedState)
        => ResolveMatchingStartingPoseTime(gesture?.StartingPose?.AnimationExport,
            gesture?.StartingPose?.AnimationDuration ?? 0,
            inheritedState?.Animation, inheritedState?.AnimationTime ?? 0);

    internal static float? ResolveMatchingStartingPoseTime(ExportEntry startingPoseAnimation,
        float startingPoseDuration, ExportEntry inheritedAnimation,
        float inheritedAnimationTime)
    {
        // A TrackGesture's starting pose is the base beneath every authored gesture/pose key. It
        // must retain the phase already running on the actor even when this node also has keys.
        // Restarting E22's standing idle at its authored offset makes the actor visibly snap just
        // before WI_WallLeanLeftEnter blends in.
        if (startingPoseAnimation is null
            || inheritedAnimation is null
            || !IsSameAnimationExport(startingPoseAnimation, inheritedAnimation))
        {
            return null;
        }

        return Math.Clamp(inheritedAnimationTime, 0, startingPoseDuration);
    }

    private static DialogueGesturePoseState ResolveDialogueGestureEndState(GestureTrackOption gesture,
        float playbackDuration, float? startingPoseTimeOverride)
    {
        if (gesture is null)
        {
            return null;
        }

        AnimationPreviewControl.AnimationTimelineClip basePose = gesture.Timeline
            .Where(clip => clip.IsBaseLayer && clip.AnimationExport is not null
                           && playbackDuration >= clip.StartTime
                           && playbackDuration <= clip.EndTime + 0.0001f)
            .OrderBy(clip => clip.StartTime)
            .LastOrDefault();
        if (basePose is not null)
        {
            return new DialogueGesturePoseState(basePose.AnimationExport,
                ResolveGestureAnimationTime(playbackDuration, basePose.StartTime,
                    basePose.AnimationStartTime, basePose.AnimationEndTime, basePose.PlayRate, basePose.Loop));
        }

        GesturePreviewExportLoader.GestureAnimationItem startingPose = gesture.StartingPose;
        if (startingPose?.AnimationExport is null)
        {
            return null;
        }

        float animationStart = Math.Clamp(startingPoseTimeOverride ?? startingPose.Settings.StartOffset,
            0, startingPose.AnimationDuration);
        float timelineStart = gesture.Timeline.Count > 0
            ? Math.Min(0, gesture.Timeline.Min(clip => clip.StartTime))
            : 0;
        return new DialogueGesturePoseState(startingPose.AnimationExport,
            ResolveGestureAnimationTime(playbackDuration, timelineStart, animationStart,
                startingPose.AnimationDuration, 1, loop: true));
    }

    private bool TryResolveInheritedPlayerRootMotionAlignment(string actorTag, GestureTrackOption gesture,
        IEnumerable<DialogueSegmentRuntime> precedingRuntimes, out float yawOffset, out float facingYawOffset)
    {
        yawOffset = 0;
        facingYawOffset = 0;
        if (!string.Equals(actorTag, "Player", StringComparison.OrdinalIgnoreCase) || gesture is null)
        {
            return false;
        }

        ExportEntry[] currentAnimations = GetDialogueGestureAnimations(gesture);
        if (currentAnimations.Length == 0)
        {
            return false;
        }

        // A no-data reply may sit between two parts of the same locomotion gesture. Walk backward
        // through the route that was actually selected, but stop at the first authored Player
        // gesture: a different animation starts a new movement context and must not inherit an
        // older stage correction. This cannot use DialogueTimelineSegment.Parent because merge
        // nodes such as CerMir E2 have more than one valid incoming route.
        IEnumerable<(IReadOnlyList<ExportEntry> Animations, bool IsAligned, float YawOffset,
            float FacingYawOffset)> precedingGestureStates =
            (precedingRuntimes ?? Enumerable.Empty<DialogueSegmentRuntime>()).Reverse()
            .Where(runtime => runtime.ActorGestureAssignments.ContainsKey(actorTag))
            .Select(runtime =>
            {
                GestureTrackOption precedingGesture = runtime.ActorGestureAssignments[actorTag];
                return ((IReadOnlyList<ExportEntry>)GetDialogueGestureAnimations(precedingGesture),
                    runtime.AlignedPlayerRootMotionActors.Contains(actorTag),
                    runtime.ActorRootMotionYawOffsets.GetValueOrDefault(actorTag),
                    runtime.ActorRootMotionFacingYawOffsets.GetValueOrDefault(actorTag));
            });
        return TryResolvePlayerRootMotionAlignmentFromPrecedingGestures(actorTag, currentAnimations,
            precedingGestureStates, out yawOffset, out facingYawOffset);
    }

    private IEnumerable<DialogueSegmentRuntime> GetStructuralDialoguePredecessorRuntimes(
        DialogueTimelineSegment segment)
    {
        var predecessors = new Stack<DialogueSegmentRuntime>();
        for (DialogueTimelineSegment ancestor = segment?.Parent; ancestor is not null; ancestor = ancestor.Parent)
        {
            if (dialogueRuntimeCache.TryGetValue(ancestor, out DialogueSegmentRuntime runtime))
            {
                predecessors.Push(runtime);
            }
        }
        return predecessors;
    }

    private static ExportEntry[] GetDialogueGestureAnimations(GestureTrackOption gesture) =>
        gesture?.Timeline.Where(clip => clip.AnimationExport is not null)
            .Select(clip => clip.AnimationExport)
            .DistinctBy(animation => (animation.FileRef, animation.UIndex))
            .ToArray() ?? [];

    internal static bool HaveMatchingDialogueGestureAnimation(IEnumerable<ExportEntry> left,
        IEnumerable<ExportEntry> right)
    {
        ExportEntry leftAnimation = left?.FirstOrDefault(animation => animation is not null);
        ExportEntry rightAnimation = right?.FirstOrDefault(animation => animation is not null);
        return IsSameAnimationExport(leftAnimation, rightAnimation);
    }

    internal static bool ShouldInheritPlayerRootMotionAlignment(string actorTag, bool previousAligned,
        bool sharesGestureAnimation) =>
        string.Equals(actorTag, "Player", StringComparison.OrdinalIgnoreCase)
        && previousAligned
        && sharesGestureAnimation;

    internal static bool TryResolvePlayerRootMotionAlignmentFromPrecedingGestures(string actorTag,
        IReadOnlyList<ExportEntry> currentAnimations,
        IEnumerable<(IReadOnlyList<ExportEntry> Animations, bool IsAligned, float YawOffset,
            float FacingYawOffset)> precedingGestureStates,
        out float yawOffset, out float facingYawOffset)
    {
        yawOffset = 0;
        facingYawOffset = 0;
        if (!string.Equals(actorTag, "Player", StringComparison.OrdinalIgnoreCase)
            || currentAnimations is null || currentAnimations.Count == 0)
        {
            return false;
        }

        // The input is nearest-first. Its first entry is therefore the last authored Player
        // gesture on the selected route; do not jump across a different movement gesture.
        foreach ((IReadOnlyList<ExportEntry> animations, bool isAligned, float priorYawOffset,
                     float priorFacingYawOffset) in precedingGestureStates ?? [])
        {
            bool sharesAnimation = HaveMatchingDialogueGestureAnimation(currentAnimations, animations);
            if (!ShouldInheritPlayerRootMotionAlignment(actorTag, isAligned, sharesAnimation))
            {
                return false;
            }

            yawOffset = priorYawOffset;
            facingYawOffset = priorFacingYawOffset;
            return true;
        }
        return false;
    }

    internal static bool IsEligibleActorTrackMove(ExportEntry trackMove, IEnumerable<ExportEntry> cameraTrackMoves)
        => trackMove is not null
           && (cameraTrackMoves is null
               || cameraTrackMoves.All(cameraTrack => !IsSameExport(trackMove, cameraTrack)));

    internal static bool IsActorMatchingInterpGroup(ExportEntry group)
        => GetReferencedExports(group, "InterpTracks").Any();

    internal static bool IsCameraTrackGroup(ExportEntry group, bool hasFovTrack)
        => hasFovTrack
           || GetInterpGroupName(group).StartsWith("Cam", StringComparison.OrdinalIgnoreCase);

    internal static bool IsEligibleActorTrackGroup(ExportEntry group, string actorTag)
        => !string.Equals(actorTag, "player", StringComparison.OrdinalIgnoreCase)
           || group is not null
           && GetCanonicalInterpGroupName(group).Equals("Player", StringComparison.OrdinalIgnoreCase);

    private static ExportEntry FindOwningInterpData(ExportEntry track)
        => track?.Parent is ExportEntry interpGroup && interpGroup.Parent is ExportEntry interpData ? interpData : null;

    private static IEnumerable<ExportEntry> GetReferencedExports(ExportEntry export, string propertyName)
    {
        ArrayProperty<ObjectProperty> references = export?.GetProperty<ArrayProperty<ObjectProperty>>(propertyName);
        if (references is null)
        {
            yield break;
        }

        foreach (ObjectProperty reference in references)
        {
            if (export.FileRef.TryGetUExport(reference.Value, out ExportEntry referencedExport))
            {
                yield return referencedExport;
            }
        }
    }

    private static IReadOnlyList<ExportEntry> GetAllInterpPlaybackGroups(ExportEntry interpData) =>
        GetReferencedExports(interpData, "InterpGroups")
            .Where(group => !group.IsA("SFXSceneGroup"))
            .ToArray();

    internal static IReadOnlyList<ExportEntry> GetActiveInterpGroups(ExportEntry interpData,
        ExportEntry selectedSceneGroup)
    {
        List<ExportEntry> groups = GetReferencedExports(interpData, "InterpGroups").ToList();
        IReadOnlyList<ExportEntry> sceneGroups = groups.Where(group => group.IsA("SFXSceneGroup")).ToArray();
        if (sceneGroups.Count == 0)
        {
            return groups;
        }

        ExportEntry activeScene = selectedSceneGroup is not null
                                  && sceneGroups.Any(scene => IsSameExport(scene, selectedSceneGroup))
            ? selectedSceneGroup
            : null;

        var activeGroups = new List<ExportEntry>();
        ExportEntry currentScene = null;
        foreach (ExportEntry group in groups)
        {
            if (group.IsA("SFXSceneGroup"))
            {
                currentScene = group;
                continue;
            }
            // Groups preceding the first scene marker are shared. Once a marker is encountered,
            // only the branch selected by the authored SceneShop graph is active in-game.
            if (currentScene is null || IsSameExport(currentScene, activeScene))
            {
                activeGroups.Add(group);
            }
        }
        return activeGroups;
    }

    private static IReadOnlyList<ExportEntry> GetSceneShopGroups(ExportEntry interpData) =>
        GetReferencedExports(interpData, "InterpGroups")
            .Where(group => group.IsA("SFXSceneGroup"))
            .ToArray();

    private DialogueTimelineSegment GetDialogueSceneShopContextSegment() =>
        dialogueSceneShopContextSegment
        ?? dialogueTimelineSegments.FirstOrDefault(segment =>
            ReferenceEquals(segment.Node, dialogueNodePreview?.Node))
        ?? activeDialogueTimelineSegment;

    private ExportEntry GetSelectedSceneShopGroup(ExportEntry interpData,
        DialogueTimelineSegment segment = null)
    {
        segment ??= GetDialogueSceneShopContextSegment();
        if (interpData is null || segment is null
                               || !dialogueSceneShopSelections.TryGetValue(
                                   GetDialogueSceneShopSelectionKey(segment, interpData),
                out int sceneUIndex))
        {
            return null;
        }
        return interpData.FileRef.TryGetUExport(sceneUIndex, out ExportEntry sceneGroup)
            ? sceneGroup
            : null;
    }

    private IReadOnlyList<ExportEntry> GetSelectedInterpGroups(ExportEntry interpData) =>
        GetActiveInterpGroups(interpData, GetSelectedSceneShopGroup(interpData));

    private static string GetInterpGroupName(ExportEntry group)
        => group.GetProperty<NameProperty>("GroupName")?.Value.Instanced ?? group.ObjectName.Instanced;

    private static string GetCanonicalInterpGroupName(ExportEntry group)
    {
        string groupName = GetInterpGroupName(group);
        int suffixStart = groupName.Length;
        while (suffixStart > 0 && char.IsDigit(groupName[suffixStart - 1]))
        {
            suffixStart--;
        }
        return suffixStart < groupName.Length ? groupName[..suffixStart] : groupName;
    }

    private CurveEditor3DFovModel LoadCameraFovModel(ExportEntry group,
        IDictionary<int, CurveEditor3DFovModel> fovModelsByExport)
    {
        ExportEntry fovTrack = GetReferencedExports(group, "InterpTracks").FirstOrDefault(track =>
            track.ClassName == "InterpTrackFloatProp"
            && (string.Equals(track.GetProperty<NameProperty>("PropertyName")?.Value.Instanced, "FOVAngle",
                    StringComparison.OrdinalIgnoreCase)
                || string.Equals(track.GetProperty<StrProperty>("TrackTitle")?.Value, "FOVAngle",
                    StringComparison.OrdinalIgnoreCase)));
        if (fovTrack is null)
        {
            return null;
        }
        if (fovModelsByExport.TryGetValue(fovTrack.UIndex, out CurveEditor3DFovModel existingModel))
        {
            return existingModel;
        }

        var fovModel = new CurveEditor3DFovModel();
        fovModel.Load(fovTrack);
        fovModel.Changed += FovModel_Changed;
        fovModelsByExport[fovTrack.UIndex] = fovModel;
        return fovModel;
    }

    private static IEnumerable<ExportEntry> FindDirectorTracks(ExportEntry interpData,
        ExportEntry selectedSceneGroup = null)
    {
        foreach (ExportEntry group in GetActiveInterpGroups(interpData, selectedSceneGroup))
        {
            foreach (ExportEntry track in GetReferencedExports(group, "InterpTracks"))
            {
                if (track.ClassName == "InterpTrackDirector")
                {
                    yield return track;
                }
            }
        }
    }

    private List<DirectorCameraCut> BuildDirectorCameraCuts(ExportEntry directorTrack,
        IReadOnlyDictionary<string, TrackMovePlaybackOption> cameraOptionsByGroup,
        IReadOnlyDictionary<string, ExportEntry> groupsByName)
    {
        ArrayProperty<StructProperty> cutTrack = directorTrack.GetProperty<ArrayProperty<StructProperty>>("CutTrack");
        if (cutTrack is null)
        {
            return [];
        }

        ExportEntry owningInterpData = FindOwningInterpData(directorTrack);
        ExportEntry selectedSceneGroup = GetSelectedSceneShopGroup(owningInterpData);
        ExportEntry switchCameraTrack = FindSwitchCameraTrack(owningInterpData, selectedSceneGroup);
        HashSet<string> switchCameraGroups = owningInterpData is not null
            ? GetActiveInterpGroups(owningInterpData, selectedSceneGroup)
                .Where(g => GetReferencedExports(g, "InterpTracks").Any(t => t.IsA("BioEvtSysTrackSwitchCamera")))
                .Select(GetInterpGroupName)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        return cutTrack
            .Select(cut => new
            {
                Time = cut.GetProp<FloatProperty>("Time")?.Value ?? 0,
                GroupName = cut.GetProp<NameProperty>("TargetCamGroup")?.Value.Instanced,
            })
            .Where(cut => !string.IsNullOrWhiteSpace(cut.GroupName))
            .Select(cut =>
            {
                ExportEntry group = groupsByName.GetValueOrDefault(cut.GroupName);
                string actorTag = GetCameraActorTag(group);
                PlacedCameraState placedCamera = !string.IsNullOrWhiteSpace(actorTag)
                    ? dialoguePlacedCameras.GetValueOrDefault(actorTag)
                    : null;
                bool isConvCamera = DialoguePreviewTracks.IsConversationCameraGroup(cut.GroupName, switchCameraGroups);
                return new DirectorCameraCut
                {
                    Time = cut.Time,
                    GroupName = cut.GroupName,
                    Camera = cameraOptionsByGroup.GetValueOrDefault(cut.GroupName),
                    SwitchCameraTrack = isConvCamera
                                        && TryResolveSwitchCamera(switchCameraTrack, cut.Time,
                                            useForNextCamera: false, out _)
                        ? switchCameraTrack
                        : null,
                    CameraActorTag = actorTag,
                    CameraActor = placedCamera?.Actor,
                    FallbackOrigin = placedCamera?.Origin,
                    FallbackFovDegrees = placedCamera?.FovDegrees,
                };
            })
            .Where(cut => ShouldRetainDirectorCameraCut(cut.Camera is not null,
                cut.SwitchCameraTrack is not null, cut.CameraActorTag))
            .OrderBy(cut => cut.Time)
            .ToList();
    }

    internal static string GetCameraActorTag(ExportEntry group) =>
        group?.GetProperty<NameProperty>("m_nmSFXFindActor")?.Value.Instanced;

    internal static bool ShouldRetainDirectorCameraCut(bool hasTrackMove, bool hasSwitchCamera,
        string cameraActorTag) =>
        hasTrackMove || hasSwitchCamera || !string.IsNullOrWhiteSpace(cameraActorTag);

    internal static CameraOrigin ResolveDialogueCameraSeed(CameraOrigin? placed, CameraOrigin? authored,
        CameraOrigin? cached, CameraOrigin viewport) =>
        placed ?? authored ?? cached ?? viewport;

    internal static float ResolveDialogueCameraFovSeed(float? placed, float? authored, float? cached,
        float viewport) =>
        placed ?? authored ?? cached ?? viewport;

    private static ExportEntry FindSwitchCameraTrack(ExportEntry interpData, ExportEntry selectedSceneGroup = null)
    {
        ExportEntry[] activeGroups = GetActiveInterpGroups(interpData, selectedSceneGroup).ToArray();
        // Prefer the Conversation group, then fall back to any group carrying a BioEvtSysTrackSwitchCamera.
        return activeGroups
                   .Where(group => GetCanonicalInterpGroupName(group)
                       .Equals("Conversation", StringComparison.OrdinalIgnoreCase))
                   .SelectMany(group => GetReferencedExports(group, "InterpTracks"))
                   .FirstOrDefault(track => track.IsA("BioEvtSysTrackSwitchCamera"))
               ?? activeGroups
                   .SelectMany(group => GetReferencedExports(group, "InterpTracks"))
                   .FirstOrDefault(track => track.IsA("BioEvtSysTrackSwitchCamera"));
    }

    private void RefreshDialogueStageCameraEditor(DialogueNodeExtended node)
    {
        StageConversationContext context = ActiveDialogueActorConfiguration?.StageContext;
        if (context is null || node is null
                            || !TryFindDialogueStageCameraTarget(node, context,
                                out ExportEntry switchCameraTrack, out NameReference cameraName))
        {
            SetDialogueStageCameraEditorAvailability(false,
                "The active node has no switch-camera value matching a BioStage camera-list bone.");
            return;
        }

        if (dialogueStageCameraEditor is null)
        {
            dialogueStageCameraEditor = new BioStageEditor { CompactCameraMode = true };
            dialogueStageCameraEditor.StageDataChanged += DialogueStageCameraEditor_StageDataChanged;
            DialogueStageCameraEditorHost.Content = dialogueStageCameraEditor;
        }

        if (dialogueStageCameraName == cameraName
            && dialogueStageSwitchCameraTrack?.FileRef == switchCameraTrack.FileRef
            && dialogueStageSwitchCameraTrack.UIndex == switchCameraTrack.UIndex)
        {
            SetDialogueStageCameraEditorAvailability(true,
                $"Edit {cameraName.Instanced} in {Path.GetFileName(context.MainPackage.FilePath)} and save the highest-mounted base PCC.");
            return;
        }

        bool loaded = dialogueStageCameraEditor.LoadLinkedStageCamera(switchCameraTrack, context, cameraName);
        if (!loaded)
        {
            SetDialogueStageCameraEditorAvailability(false,
                $"'{cameraName.Instanced}' is in the stage camera list, but its RefSkeleton bone could not be loaded.");
            return;
        }

        dialogueStageSwitchCameraTrack = switchCameraTrack;
        dialogueStageCameraName = cameraName;
        SetDialogueStageCameraEditorAvailability(true,
            $"Edit {cameraName.Instanced} in {Path.GetFileName(context.MainPackage.FilePath)} and save the highest-mounted base PCC.");
    }

    private bool TryFindDialogueStageCameraTarget(DialogueNodeExtended node, StageConversationContext context,
        out ExportEntry switchCameraTrack, out NameReference cameraName)
    {
        switchCameraTrack = null;
        cameraName = NameReference.None;
        foreach (ExportEntry interpData in GetDialogueNodeInterpDatas(node))
        {
            ExportEntry candidateTrack = FindSwitchCameraTrack(interpData, GetSelectedSceneShopGroup(interpData));
            ArrayProperty<StructProperty> cameras = candidateTrack?
                .GetProperty<ArrayProperty<StructProperty>>("m_aCameras");
            if (cameras is not { Count: > 0 })
            {
                continue;
            }

            var candidateIndexes = new List<int>();
            ArrayProperty<StructProperty> trackKeys = candidateTrack
                .GetProperty<ArrayProperty<StructProperty>>("m_aTrackKeys");
            int keyCount = Math.Min(cameras.Count, trackKeys?.Count ?? 0);
            if (keyCount > 0)
            {
                float localTime = ReferenceEquals(activeDialogueTimelineSegment?.Node, node)
                    ? Math.Max(0, dialogueTimelineCurrentTime - activeDialogueTimelineSegment.StartTime)
                    : 0;
                float[] keyTimes = trackKeys.Take(keyCount)
                    .Select(key => key.GetProp<FloatProperty>("fTime")?.Value ?? 0)
                    .ToArray();
                bool[] queuedKeys = cameras.Take(keyCount)
                    .Select(key => key.GetProp<BoolProperty>("bUseForNextCamera")?.Value == true)
                    .ToArray();
                int activeIndex = GetSwitchCameraKeyIndex(keyTimes, queuedKeys, localTime,
                    queued: false);
                if (activeIndex >= 0)
                {
                    candidateIndexes.Add(activeIndex);
                }
            }
            candidateIndexes.AddRange(Enumerable.Range(0, cameras.Count)
                .Where(index => !candidateIndexes.Contains(index)));

            foreach (int index in candidateIndexes)
            {
                NameReference candidateName = cameras[index]
                    .GetProp<NameProperty>("nmStageSpecificCam")?.Value ?? NameReference.None;
                if (candidateName == NameReference.None
                    || !context.StageCameraNames.Contains(candidateName)
                    || !context.StageCameras.ContainsKey(candidateName.Instanced))
                {
                    continue;
                }

                switchCameraTrack = candidateTrack;
                cameraName = candidateName;
                return true;
            }
        }
        return false;
    }

    private void SetDialogueStageCameraEditorAvailability(bool available, string toolTip)
    {
        if (StageCameraEditorTab is null || StageCameraTabContent is null)
        {
            return;
        }

        StageCameraEditorTab.IsEnabled = available;
        StageCameraEditorTab.ToolTip = toolTip;
        StageCameraTabContent.IsEnabled = available;
        StageCameraTabContent.Opacity = available ? 1 : 0.45;
        if (!available)
        {
            dialogueStageCameraName = null;
            dialogueStageSwitchCameraTrack = null;
        }
    }

    private void DialogueStageCameraEditor_StageDataChanged(object sender, EventArgs e)
    {
        // Slider changes already exist in the embedded editor's in-memory camera/bone model. Apply that
        // model immediately; the timer remains responsible for the heavier shared-context reprojection.
        PreviewActiveDialogueStageCamera();
        dialogueStageContextRefreshTimer.Stop();
        dialogueStageContextRefreshTimer.Start();
    }

    private void DialogueStageContextRefreshTimer_Tick(object sender, EventArgs e)
    {
        dialogueStageContextRefreshTimer.Stop();
        StageConversationContext context = ActiveDialogueActorConfiguration?.StageContext;
        if (context is null)
        {
            return;
        }

        try
        {
            context.RefreshStageData();
            if (isDialogueConversationPreview && dialogueTimelineActivePath.Count > 0
                                              && dialogueTimelineActivePath.All(dialogueRuntimeCache.ContainsKey))
            {
                ReprojectDialogueActivePathCameraStates();
            }
            RefreshDialogueStageCameraEditor(dialogueNodePreview?.Node);
            PreviewActiveDialogueStageCamera();
            SceneStatus = $"Updated stage camera in {Path.GetFileName(context.MainPackage.FilePath)}. Save the base PCC to keep the change.";
        }
        catch (Exception exception)
        {
            SceneStatus = $"Unable to refresh the edited stage camera: {exception.Message}";
        }
    }

    private void PreviewActiveDialogueStageCamera()
    {
        StageConversationContext context = ActiveDialogueActorConfiguration?.StageContext;
        if (dialogueStageCameraName is not { } cameraName)
        {
            return;
        }

        StageCameraDefinition camera;
        if (dialogueStageCameraEditor is null
            || !dialogueStageCameraEditor.TryGetStageCameraDefinition(cameraName, out camera))
        {
            if (context?.StageCameras.TryGetValue(cameraName.Instanced, out camera) != true)
            {
                return;
            }
        }

        ApplySwitchCamera(new ResolvedSwitchCamera(camera.Origin,
            camera.FovDegrees ?? ConversationSwitchCameraFovDegrees));
        UpdateCameraPositionText();
        UpdateCameraRotationText();
        SceneViewer?.MarkRenderDirty();
    }

    private bool TryResolveSwitchCamera(ExportEntry switchCameraTrack, float time, bool useForNextCamera,
        out ResolvedSwitchCamera camera)
    {
        camera = null;
        StageConversationContext stageContext = ActiveDialogueActorConfiguration?.StageContext
                                                ?? trackAnchorStageContext;
        IReadOnlyDictionary<string, CameraOrigin> stageNodes =
            ActiveDialogueActorConfiguration?.StageContext.StageNodeOrigins
            ?? trackAnchorStageContext?.StageNodeOrigins;
        ArrayProperty<StructProperty> cameraKeys = switchCameraTrack?
            .GetProperty<ArrayProperty<StructProperty>>("m_aCameras");
        ArrayProperty<StructProperty> trackKeys = switchCameraTrack?
            .GetProperty<ArrayProperty<StructProperty>>("m_aTrackKeys");
        int keyCount = Math.Min(cameraKeys?.Count ?? 0, trackKeys?.Count ?? 0);
        if (stageContext is null || stageNodes is null || keyCount == 0)
        {
            return false;
        }

        float[] keyTimes = trackKeys.Take(keyCount)
            .Select(key => key.GetProp<FloatProperty>("fTime")?.Value ?? 0)
            .ToArray();
        bool[] queuedKeys = cameraKeys.Take(keyCount)
            .Select(key => key.GetProp<BoolProperty>("bUseForNextCamera")?.Value == true)
            .ToArray();
        int keyIndex = GetSwitchCameraKeyIndex(keyTimes, queuedKeys, time, useForNextCamera);
        if (keyIndex < 0)
        {
            return false;
        }
        string stageBone = cameraKeys[keyIndex].GetProp<NameProperty>("nmStageSpecificCam")?.Value.Instanced;
        if (string.IsNullOrWhiteSpace(stageBone) || stageBone.Equals("None", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (stageContext.StageCameras.TryGetValue(stageBone, out StageCameraDefinition stageCamera))
        {
            camera = new ResolvedSwitchCamera(stageCamera.Origin,
                stageCamera.FovDegrees ?? ConversationSwitchCameraFovDegrees);
            return true;
        }
        if (stageNodes.TryGetValue(stageBone, out CameraOrigin stageNode))
        {
            camera = new ResolvedSwitchCamera(stageNode, ConversationSwitchCameraFovDegrees);
            return true;
        }
        return false;
    }

    internal static int GetActiveSwitchCameraKeyIndex(IReadOnlyList<float> keyTimes, float time)
    {
        if (keyTimes is not { Count: > 0 })
        {
            return -1;
        }

        int keyIndex = 0;
        for (int index = 1; index < keyTimes.Count; index++)
        {
            if (keyTimes[index] > time)
            {
                break;
            }
            keyIndex = index;
        }
        return keyIndex;
    }

    internal static int GetSwitchCameraKeyIndex(IReadOnlyList<float> keyTimes,
        IReadOnlyList<bool> useForNextCamera, float time, bool queued)
    {
        int keyCount = Math.Min(keyTimes?.Count ?? 0, useForNextCamera?.Count ?? 0);
        int keyIndex = -1;
        for (int index = 0; index < keyCount; index++)
        {
            if (keyTimes[index] > time)
            {
                break;
            }
            if (useForNextCamera[index] == queued)
            {
                keyIndex = index;
            }
        }
        return keyIndex;
    }

    private static IEnumerable<ExportEntry> FindGestureTracksInInterpData(ExportEntry interpData,
        ExportEntry selectedSceneGroup = null)
    {
        if (interpData is null)
        {
            yield break;
        }

        ArrayProperty<ObjectProperty> groupRefs = interpData.GetProperty<ArrayProperty<ObjectProperty>>("InterpGroups");
        if (groupRefs is null)
        {
            yield break;
        }

        HashSet<int> activeGroupIndexes = GetActiveInterpGroups(interpData, selectedSceneGroup)
            .Select(group => group.UIndex).ToHashSet();
        foreach (ObjectProperty groupRef in groupRefs)
        {
            if (groupRef.ResolveToExport(interpData.FileRef, null) is not ExportEntry group)
            {
                continue;
            }
            if (!activeGroupIndexes.Contains(group.UIndex))
            {
                continue;
            }

            ArrayProperty<ObjectProperty> trackRefs = group.GetProperty<ArrayProperty<ObjectProperty>>("InterpTracks");
            if (trackRefs is null)
            {
                continue;
            }

            foreach (ObjectProperty trackRef in trackRefs)
            {
                if (trackRef.ResolveToExport(interpData.FileRef, null) is ExportEntry track
                    && track.IsA("BioEvtSysTrackGesture"))
                {
                    yield return track;
                }
            }
        }
    }

    private async Task InitializePreviewActorModelsAsync()
    {
        if (CurrentLoadedExport is null)
        {
            SetPreviewActorStatus("Select an InterpTrackMove export to load actor models.");
            return;
        }

        MEGame game = CurrentLoadedExport.Game;
        string databasePath = AssetDatabaseWindow.GetDBPath(game);
        List<MeshRecord> meshes = [];
        try
        {
            if (File.Exists(databasePath))
            {
                SetPreviewActorStatus($"Loading {game} actor models...");
                var database = new AssetDB();
                await AssetDatabaseWindow.LoadDatabase(databasePath, game, database, CancellationToken.None);
                if (database.DatabaseVersion == AssetDatabaseWindow.dbCurrentBuild)
                {
                    meshes = database.Meshes
                        .Where(mesh => mesh.IsSkeleton && mesh.Usages.Count > 0)
                        .OrderBy(mesh => mesh.MeshName, StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    previewAssetDatabase = database;
                    previewAssetFiles = database.FileList
                        .Select(file => (file.FileName, database.ContentDir[file.DirectoryKey]))
                        .ToList();
                    previewAssetFilePaths = await AssetDatabaseFilePathResolver.BuildIndexAsync(database, game,
                        CancellationToken.None).ConfigureAwait(true);
                    previewActorMeshes = meshes;
                }
                else
                {
                    SetPreviewActorStatus($"The {game} Asset Database is out of date; using level/package actor lookup.");
                }
            }
            else if (ActiveDialogueActorConfiguration is null)
            {
                SetPreviewActorStatus($"No {game} Asset Database found. Generate one in the Asset Database tool.");
                return;
            }
            else
            {
                SetPreviewActorStatus($"No {game} Asset Database found; loading actors directly from level and squadmate packages...");
            }

            DialogueNodePreviewConfiguration actorConfiguration = ActiveDialogueActorConfiguration;
            if (actorConfiguration is not null)
            {
                // Load level backdrops and level lights first so actors join live level lighting and shader caches.
                await LoadDialoguePreviewLevelsAsync(actorConfiguration).ConfigureAwait(true);
                ResolveDialoguePreviewActorConstructions();
            }

            using (RenderContext.BeginLoad())
            {
                for (int actorIndex = 0; actorIndex < previewActors.Count; actorIndex++)
                {
                    PreviewActorConfiguration actor = previewActors[actorIndex];
                    HashSet<PreviewActorModelComponent> loadedConstruction = actorConfiguration is not null
                        ? LoadCachedActorConstruction(actorIndex, actor)
                        : [];
                    foreach (PreviewActorModelComponent component in Enum.GetValues<PreviewActorModelComponent>())
                    {
                        if (loadedConstruction.Contains(component))
                        {
                            continue;
                        }
                        if (component is not PreviewActorModelComponent.Body
                            && string.IsNullOrEmpty(GetPreviewActorModelName(actor, component)))
                        {
                            previewActorModels.ElementAtOrDefault(actorIndex)?.Remove(component);
                            continue;
                        }
                        string configuredName = GetPreviewActorModelName(actor, component);
                        bool loadedComponent = false;
                        MeshRecord resolvedRecord = null;
                        if (previewAssetDatabase is not null && meshes.Count > 0)
                        {
                            MeshRecord configuredMesh = FindConfiguredPreviewActorMesh(meshes, actor, component);
                            resolvedRecord = actorConfiguration is not null
                                ? configuredMesh
                                : actor.BaseGameModelsOnly
                                    ? configuredMesh
                                    : configuredMesh ?? PreviewActorModelDefaults.FindDefaultMesh(meshes, previewAssetDatabase, component, game);
                            if (resolvedRecord is not null)
                            {
                                SetPreviewActorModelName(actor, component, resolvedRecord.MeshName);
                                // When BaseGameModelsOnly is set (e.g., Shepard), try strictly base-game AssetDB
                                // usages first so installed base-game BIOG_* packages take priority over mod copies.
                                loadedComponent = TryLoadPreviewActorModel(actorIndex, component, resolvedRecord,
                                    actor.BaseGameModelsOnly, out _, allowModFallback: !actor.BaseGameModelsOnly);
                            }
                        }
                        if (!loadedComponent && !string.IsNullOrWhiteSpace(configuredName))
                        {
                            loadedComponent = TryLoadPreviewActorModelFromInstalledPackages(actorIndex, component,
                                configuredName, game, actor.BaseGameModelsOnly);
                        }
                        if (!loadedComponent && actor.BaseGameModelsOnly && resolvedRecord is not null)
                        {
                            loadedComponent = TryLoadPreviewActorModel(actorIndex, component, resolvedRecord,
                                baseGameOnly: false, out _);
                        }
                        // If a Player actor's configured body outfit (e.g. CTHb in LE1 or a modded install) could not
                        // be loaded, fall back to alternate player casual/armor bodies so skeletal animation works.
                        if (!loadedComponent && component is PreviewActorModelComponent.Body && actor.BaseGameModelsOnly)
                        {
                            bool isFemale = actorConfiguration?.PlayerSelection.UseFemaleLines ?? true;
                            foreach (string fallbackBody in DialoguePreviewTracks.GetFallbackPlayerBodyMeshNames(isFemale))
                            {
                                if (string.Equals(fallbackBody, configuredName, StringComparison.OrdinalIgnoreCase))
                                {
                                    continue;
                                }
                                MeshRecord fallbackRecord = meshes.FirstOrDefault(m =>
                                    string.Equals(m.MeshName, fallbackBody, StringComparison.OrdinalIgnoreCase));
                                if ((fallbackRecord is not null && TryLoadPreviewActorModel(actorIndex, component, fallbackRecord, baseGameOnly: true, out _, allowModFallback: false))
                                    || TryLoadPreviewActorModelFromInstalledPackages(actorIndex, component, fallbackBody, game, preferBaseGame: true)
                                    || (fallbackRecord is not null && TryLoadPreviewActorModel(actorIndex, component, fallbackRecord, baseGameOnly: false, out _)))
                                {
                                    SetPreviewActorModelName(actor, component, fallbackBody);
                                    loadedComponent = true;
                                    break;
                                }
                            }
                        }
                    }
                }
            }
            ApplyEffectiveLightingMode();
            RequestGameShaderPreparation();
            SynchronizePreviewActorControls();
            if (dialogueNodePreview is not null)
            {
                if (isDialogueConversationPreview)
                {
                    // Cache-free instant startup: resolve only the start node on demand instead of
                    // pre-building every node and SceneShop permutation in the conversation upfront.
                    ShowDialogueConversationPreviewUi();
                    if (dialogueTimelineStartSegment is not null)
                    {
                        EnsureDialogueRuntimeCached(dialogueTimelineStartSegment);
                    }
                    bool hasUnresolvedSceneShopChoices = dialogueSceneShopChoicesByInterpData.Values
                        .Any(choice => choice.SelectedOption is null);
                    if (hasUnresolvedSceneShopChoices)
                    {
                        SceneStatus = "Choose each SceneShop path when playback reaches its dialogue node.";
                    }
                    ResetDialogueWorkingMemoryHistory();
                }
                else
                {
                    ConfigureDialoguePreviewPlayback();
                }
                StartDialogueTimelinePlaybackAt(0, reconstruct: true);
                if (pendingDialogueLevelCameraPreset is { } cameraPreset)
                {
                    pendingDialogueLevelCameraPreset = null;
                    ApplyLevelCameraPreset(cameraPreset);
                }
            }
            SetPreviewActorStatus(meshes.Count == 0
                ? $"Loaded {previewActors.Count} dialogue actor(s) directly from packages."
                : generatedDialogueActorConfiguration is not null && dialogueNodePreview is null
                    ? $"Generated {previewActors.Count} scene actor(s); {meshes.Count:N0} skeletal models available."
                    : $"{meshes.Count:N0} skeletal actor models available.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            SetPreviewActorStatus($"Unable to load actor models: {exception.Message}");
        }
    }

    private async Task LoadDialoguePreviewLevelsAsync(DialogueNodePreviewConfiguration configuration)
    {
        string[] paths = configuration.LevelPaths.Where(File.Exists).ToArray();
        for (int index = 0; index < paths.Length; index++)
        {
            await LoadLevelAsync(paths[index], replace: index == 0).ConfigureAwait(true);
        }
        IndexDialoguePreviewCameras();
    }

    private void IndexDialoguePreviewCameras()
    {
        const float radiansToDegrees = 57.29577951308232f;
        dialoguePreviewInitialCameraOrigin = new CameraOrigin(RenderContext.Camera.Position,
            new Vector3(RenderContext.Camera.Roll, RenderContext.Camera.Pitch, RenderContext.Camera.Yaw)
            * radiansToDegrees);
        dialoguePreviewInitialCameraFovDegrees = RenderContext.Camera.FOV > 0
            ? RenderContext.Camera.FOV * radiansToDegrees
            : 60f;
        dialoguePlacedCameras.Clear();
        dialogueAuthoredCameraDefaults.Clear();
        dialogueLookAtTargets.Clear();

        IEnumerable<IMEPackage> packages = levelPackages;
        if (ActiveDialogueActorConfiguration?.Conversation?.Export?.FileRef is { } conversationPackage
            && levelPackages.All(package => !ReferenceEquals(package, conversationPackage)))
        {
            packages = packages.Append(conversationPackage);
        }

        foreach (IMEPackage package in packages.Distinct())
        {
            // CameraActor is intentionally not a renderable Level Editor proxy, so it never appears
            // in levelActors. Read it from Level.Actors instead; this also covers cameras owned by a
            // selected non-LOC BioD or BioP rather than by the conversation's LOC package.
            foreach (ExportEntry actor in EnumerateLevelActorExports(package))
            {
                if (actor.ClassName.Equals("BioLookAtTarget", StringComparison.OrdinalIgnoreCase)
                    || actor.IsA("BioLookAtTarget"))
                {
                    string lookAtTag = actor.GetProperty<NameProperty>("Tag")?.Value.Instanced;
                    if (!string.IsNullOrWhiteSpace(lookAtTag)
                        && !lookAtTag.Equals("None", StringComparison.OrdinalIgnoreCase))
                    {
                        dialogueLookAtTargets.TryAdd(lookAtTag, ReadPlacedCameraState(actor).Origin);
                    }
                }
                if (!actor.ClassName.Equals("CameraActor", StringComparison.OrdinalIgnoreCase)
                    && !actor.IsA("CameraActor"))
                {
                    continue;
                }
                string actorTag = actor.GetProperty<NameProperty>("Tag")?.Value.Instanced;
                if (string.IsNullOrWhiteSpace(actorTag)
                    || actorTag.Equals("None", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                dialoguePlacedCameras.TryAdd(actorTag, ReadPlacedCameraState(actor));
            }
        }
        IndexDialogueAuthoredCameraDefaults();
        UpdateDirectorCameraFallbacks(availableDirectorTracks);
    }

    private void IndexDialogueAuthoredCameraDefaults()
    {
        // Cam_1/Cam_2 are persistent runtime cameras and commonly have no placed export. A preview
        // may start on a stub before that actor has moved on the selected path, so seed it from the
        // first real camera curve authored for the same tag instead of from an unrelated actor curve.
        IEnumerable<DialogueNodeExtended> nodes = ActiveDialogueActorConfiguration?.Conversation?.EntryList
            .Concat(ActiveDialogueActorConfiguration.Conversation.ReplyList) ?? [];
        foreach (ExportEntry interpData in nodes.SelectMany(GetDialogueNodeInterpDatas)
                     .DistinctBy(interpData => (interpData.FileRef, interpData.UIndex)))
        {
            foreach (ExportEntry group in GetSelectedInterpGroups(interpData))
            {
                string actorTag = GetCameraActorTag(group);
                if (string.IsNullOrWhiteSpace(actorTag)
                    || dialogueAuthoredCameraDefaults.ContainsKey(actorTag))
                {
                    continue;
                }
                ExportEntry trackMove = GetReferencedExports(group, "InterpTracks")
                    .FirstOrDefault(track => track.ClassName == "InterpTrackMove");
                if (trackMove is null)
                {
                    continue;
                }
                ExportEntry fovTrack = GetReferencedExports(group, "InterpTracks").FirstOrDefault(track =>
                    track.ClassName == "InterpTrackFloatProp"
                    && (string.Equals(track.GetProperty<NameProperty>("PropertyName")?.Value.Instanced,
                            "FOVAngle", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(track.GetProperty<StrProperty>("TrackTitle")?.Value, "FOVAngle",
                            StringComparison.OrdinalIgnoreCase)));
                if (!IsCameraTrackGroup(group, fovTrack is not null))
                {
                    continue;
                }

                var trackModel = new CurveEditor3DModel();
                trackModel.Load(trackMove);
                if (trackModel.Keyframes is not { Count: > 0 } keys)
                {
                    continue;
                }
                CurveEditor3DFovModel fovModel = null;
                if (fovTrack is not null)
                {
                    fovModel = new CurveEditor3DFovModel();
                    fovModel.Load(fovTrack);
                }
                var option = new TrackMovePlaybackOption
                {
                    Group = group,
                    TrackMove = trackMove,
                    Model = trackModel,
                    FovModel = fovModel,
                };
                float firstTime = keys[0].Time;
                CameraOrigin origin = ResolveCameraTrackOrigin(option, EvaluateTrackMove(option, firstTime));
                float? fovDegrees = fovModel?.Track?.Eval(firstTime, 60f);
                dialogueAuthoredCameraDefaults[actorTag] = new PlacedCameraState(null, origin, fovDegrees);
            }
        }
    }

    private void UpdateDirectorCameraFallbacks(IEnumerable<DirectorPlaybackOption> directorOptions)
    {
        foreach (DirectorCameraCut cut in directorOptions.SelectMany(option => option.Cuts)
                     .Where(cut => cut.Camera is null && cut.SwitchCameraTrack is null
                                                   && !string.IsNullOrWhiteSpace(cut.CameraActorTag)))
        {
            PlacedCameraState placed = dialoguePlacedCameras.GetValueOrDefault(cut.CameraActorTag);
            PlacedCameraState authored = dialogueAuthoredCameraDefaults.GetValueOrDefault(cut.CameraActorTag);
            cut.CameraActor = placed?.Actor;
            cut.FallbackOrigin = ResolveDialogueCameraSeed(placed?.Origin, authored?.Origin, null,
                dialoguePreviewInitialCameraOrigin);
            cut.FallbackFovDegrees = ResolveDialogueCameraFovSeed(placed?.FovDegrees, authored?.FovDegrees,
                null, dialoguePreviewInitialCameraFovDegrees);
        }
    }

    private static IEnumerable<ExportEntry> EnumerateLevelActorExports(IMEPackage package)
    {
        foreach (ExportEntry levelExport in package.Exports.Where(export => export.ClassName == "Level"))
        {
            Level level = levelExport.GetBinaryData<Level>();
            foreach (int actorIndex in level.Actors)
            {
                if (package.TryGetUExport(actorIndex, out ExportEntry actor))
                {
                    yield return actor;
                }
            }
        }
    }

    private static PlacedCameraState ReadPlacedCameraState(ExportEntry actor)
    {
        StructProperty locationProperty = actor.GetProperty<StructProperty>("location")
                                          ?? actor.GetProperty<StructProperty>("Location");
        StructProperty rotationProperty = actor.GetProperty<StructProperty>("Rotation");
        CameraOrigin origin = new(
            locationProperty is null ? Vector3.Zero : CommonStructs.GetVector3(locationProperty),
            rotationProperty is null ? Vector3.Zero : CommonStructs.GetRotator(rotationProperty).GetDegreesVector());
        float authoredFov = actor.GetProperty<FloatProperty>("FOVAngle")?.Value ?? 0;
        float? fovDegrees = authoredFov is > 0 and < 180 ? authoredFov : null;
        return new PlacedCameraState(actor, origin, fovDegrees);
    }

    private void ShowDialogueConversationPreviewUi()
    {
        DialoguePreviewActorPanel.Visibility = Visibility.Visible;
        DialoguePreviewActorPanelSplitter.Visibility = Visibility.Visible;
        DialogueTimelinePanel.Visibility = Visibility.Visible;
        DialogueTimelineSplitter.Visibility = Visibility.Visible;
        DialogueTimelineRow.MinHeight = 140;
        if (DialogueTimelineRow.Height.Value <= 0)
        {
            DialogueTimelineRow.Height = new GridLength(260);
        }
        PreviewEditorPanel.Visibility = Visibility.Visible;
    }

    private async Task<bool> BuildDialogueRuntimeCacheAsync()
    {
        if (!isDialogueConversationPreview || dialogueTimelineSegments.Count == 0)
        {
            return false;
        }

        PauseDialogueTimeline();
        dialogueRuntimeCache.Clear();
        dialogueSceneShopRuntimeCache.Clear();
        buildingDialogueRuntimeCache = true;
        suppressDialogueCacheEditTracking = true;
        loadingDialogueTimelineSegment = true;
        DialogueTimelinePanel.IsEnabled = false;
        DialogueNodeCommitButton.IsEnabled = false;
        DialogueCacheLoadingOverlay.Visibility = Visibility.Visible;
        SceneViewer.Visibility = Visibility.Hidden;
        ActorPlaybackTrackZCheckBox.IsChecked = true;
        bool completed = false;
        Dictionary<DialogueSceneShopSelectionKey, int> originalSceneShopSelections =
            dialogueSceneShopSelections.ToDictionary();
        try
        {
            for (int index = 0; index < dialogueTimelineSegments.Count; index++)
            {
                DialogueTimelineSegment segment = dialogueTimelineSegments[index];
                IReadOnlyList<Dictionary<int, int>> selectionVariants =
                    GetDialogueSceneShopSelectionVariants(segment);
                var runtimeVariants = new Dictionary<string, DialogueSegmentRuntime>(StringComparer.Ordinal);
                for (int variantIndex = 0; variantIndex < selectionVariants.Count; variantIndex++)
                {
                    Dictionary<int, int> selectionVariant = selectionVariants[variantIndex];
                    DialogueCacheLoadingText.Text = selectionVariants.Count == 1
                        ? $"Caching {segment.NodeLabel} ({index + 1:N0} of {dialogueTimelineSegments.Count:N0})..."
                        : $"Caching {segment.NodeLabel} SceneShop path {variantIndex + 1:N0} of {selectionVariants.Count:N0} "
                          + $"({index + 1:N0} of {dialogueTimelineSegments.Count:N0} nodes)...";
                    await Dispatcher.Yield(DispatcherPriority.Background);

                    if (dialogueSceneShopChoicesBySegment.TryGetValue(segment,
                            out IReadOnlyList<DialogueSceneShopChoice> choices))
                    {
                        foreach (DialogueSceneShopChoice choice in choices)
                        {
                            dialogueSceneShopSelections.Remove(
                                GetDialogueSceneShopSelectionKey(segment, choice.InterpData));
                        }
                    }
                    foreach ((int interpDataUIndex, int sceneGroupUIndex) in selectionVariant)
                    {
                        dialogueSceneShopSelections[new DialogueSceneShopSelectionKey(segment.Reference,
                            interpDataUIndex)] = sceneGroupUIndex;
                    }

                    string runtimeKey = GetDialogueSceneShopRuntimeKey(selectionVariant);
                    runtimeVariants[runtimeKey] = BuildDialogueSegmentRuntime(segment);
                }

                dialogueSceneShopRuntimeCache[segment] = runtimeVariants;
                string selectedKey = GetDialogueSceneShopRuntimeKey(segment, originalSceneShopSelections);
                dialogueRuntimeCache[segment] = selectedKey is not null
                                                && runtimeVariants.TryGetValue(selectedKey,
                                                    out DialogueSegmentRuntime selectedRuntime)
                    ? selectedRuntime
                    : runtimeVariants.Values.First();
            }

            dialogueSceneShopSelections.Clear();
            foreach ((DialogueSceneShopSelectionKey selectionKey, int sceneGroupUIndex) in originalSceneShopSelections)
            {
                dialogueSceneShopSelections[selectionKey] = sceneGroupUIndex;
            }
            pendingDialogueWorkingPackageNodeRefreshes.Clear();
            BuildDialogueRuntimeActorSnapshots();
            activeDialogueTimelineSegment = null;
            activeDialogueSegmentRuntime = null;
            ResetDialogueTimelineActorGestures();
            completed = true;
            return true;
        }
        catch (Exception exception)
        {
            dialogueRuntimeCache.Clear();
            dialogueSceneShopRuntimeCache.Clear();
            activeDialogueTimelineSegment = null;
            activeDialogueSegmentRuntime = null;
            DialogueCacheLoadingText.Text = $"Unable to cache the conversation: {exception.Message}";
            SetPreviewActorStatus(DialogueCacheLoadingText.Text);
            return false;
        }
        finally
        {
            dialogueSceneShopSelections.Clear();
            foreach ((DialogueSceneShopSelectionKey selectionKey, int sceneGroupUIndex) in originalSceneShopSelections)
            {
                dialogueSceneShopSelections[selectionKey] = sceneGroupUIndex;
            }
            loadingDialogueTimelineSegment = false;
            buildingDialogueRuntimeCache = false;
            suppressDialogueCacheEditTracking = false;
            DialogueTimelinePanel.IsEnabled = completed;
            DialogueCacheLoadingOverlay.Visibility = completed ? Visibility.Collapsed : Visibility.Visible;
            SceneViewer.Visibility = completed ? Visibility.Visible : Visibility.Hidden;
            UpdateDialogueNodeCommitButton();
        }
    }

    private bool IsDialogueCachePresetCompatible(DialogueCachePreset preset)
    {
        if (!isDialogueConversationPreview || preset is null || dialogueNodePreview?.Conversation?.Export is not { } conversationExport
            || dialogueTimelineStartSegment is null)
        {
            return false;
        }

        string sourcePath = conversationExport.FileRef.FilePath;
        if (string.IsNullOrWhiteSpace(sourcePath)
            || !DialogueCachePathsEqual(preset.SourceFilePath, sourcePath)
            || preset.Game != conversationExport.Game
            || preset.DialogueUIndex != conversationExport.UIndex
            || !string.Equals(preset.DialogueExportPath, conversationExport.InstancedFullPath,
                StringComparison.OrdinalIgnoreCase)
            || preset.StartNodeIsReply != dialogueTimelineStartSegment.Reference.IsReply
            || preset.StartNodeIndex != dialogueTimelineStartSegment.Reference.Index
            || preset.Nodes.Count != dialogueTimelineSegments.Count)
        {
            return false;
        }

        HashSet<(bool IsReply, int NodeIndex, int LineStrRef)> cachedNodes = preset.Nodes
            .Select(node => (node.IsReply, node.NodeIndex, node.LineStrRef))
            .ToHashSet();
        return dialogueTimelineSegments.All(segment => cachedNodes.Contains((
            segment.Reference.IsReply, segment.Reference.Index, segment.Node.LineStrRef)));
    }

    private static bool DialogueCachePathsEqual(string left, string right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
        {
            return false;
        }
        try
        {
            return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException
                                          or PathTooLongException)
        {
            return false;
        }
    }

    private DialogueCachePreset SaveDialogueCachePreset(string label)
    {
        if (!isDialogueConversationPreview || dialogueRuntimeCache.Count != dialogueTimelineSegments.Count
            || dialogueNodePreview?.Conversation?.Export is not { } conversationExport)
        {
            throw new InvalidOperationException("The entire conversation cache must be ready before it can be saved.");
        }
        string sourcePath = conversationExport.FileRef.FilePath;
        var sourceInfo = new FileInfo(sourcePath);
        var preset = new DialogueCachePreset
        {
            Label = label,
            SourceFilePath = sourcePath,
            PccName = Path.GetFileName(sourcePath),
            DialogueName = dialogueNodePreview.Conversation.ConvName,
            DialogueExportPath = conversationExport.InstancedFullPath,
            DialogueUIndex = conversationExport.UIndex,
            Game = conversationExport.Game,
            SourceLastWriteUtc = sourceInfo.Exists ? sourceInfo.LastWriteTimeUtc : DateTime.MinValue,
            SourceFileSize = sourceInfo.Exists ? sourceInfo.Length : 0,
            StartNodeIsReply = dialogueTimelineStartSegment.Reference.IsReply,
            StartNodeIndex = dialogueTimelineStartSegment.Reference.Index,
            PlayerGender = dialogueNodePreview.PlayerSelection.Gender,
            LevelPaths = dialogueNodePreview.LevelPaths.Select(Path.GetFullPath)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            HenchmanAssignments = dialogueNodePreview.HenchmanAssignments.ToDictionary(pair => pair.Key,
                pair => pair.Value, StringComparer.OrdinalIgnoreCase),
            Actors = previewActors.Where(actor => actor.Construction is not null)
                .Select(actor => actor.Construction).ToList(),
            Nodes = dialogueTimelineSegments.Select(segment => CaptureDialogueCacheNode(segment)).ToList(),
        };
        loadedDialogueCachePreset = SavedDialogueCachePresetManager.Save(preset);
        SceneStatus = $"Saved dialogue cache preset '{loadedDialogueCachePreset.Label}'.";
        return loadedDialogueCachePreset;
    }

    private DialogueCacheNodePreset CaptureDialogueCacheNode(DialogueTimelineSegment segment,
        DialogueSegmentRuntime runtime = null, IReadOnlyDictionary<int, int> sceneShopSelections = null,
        bool includeSceneShopVariants = true)
    {
        runtime ??= dialogueRuntimeCache[segment];
        List<PackageExportReference> capturedSceneShopSelections = sceneShopSelections is null
            ? GetDialogueNodeInterpDatas(segment.Node)
                .Select(interpData => GetSelectedSceneShopGroup(interpData, segment))
                .Where(sceneGroup => sceneGroup is not null)
                .Select(CreateExportReference)
                .ToList()
            : sceneShopSelections.Values
                .Select(sceneUIndex => dialoguePreviewWorkingPackage.TryGetUExport(sceneUIndex,
                    out ExportEntry sceneGroup) ? sceneGroup : null)
                .Where(sceneGroup => sceneGroup is not null)
                .Select(CreateExportReference)
                .ToList();
        return new DialogueCacheNodePreset
        {
            IsReply = segment.Reference.IsReply,
            NodeIndex = segment.Reference.Index,
            LineStrRef = segment.Node.LineStrRef,
            InterpDatas = GetDialogueNodeInterpDatas(segment.Node).Select(CreateExportReference).ToList(),
            SceneShopSelections = capturedSceneShopSelections,
            SceneShopVariants = includeSceneShopVariants
                                && dialogueSceneShopChoicesBySegment.ContainsKey(segment)
                                && dialogueSceneShopRuntimeCache.TryGetValue(segment,
                                    out Dictionary<string, DialogueSegmentRuntime> variants)
                ? variants.Select(pair => CaptureDialogueCacheNode(segment, pair.Value,
                    ParseDialogueSceneShopRuntimeKey(pair.Key), includeSceneShopVariants: false)).ToList()
                : [],
            PrimaryTrackMove = CreateExportReference(runtime.PrimaryTrackMove?.TrackMove),
            TrackMoves = runtime.TrackMoves.Where(option => option.TrackMove is not null)
                .Select(option => new DialogueTrackMoveCache
                {
                    DisplayName = option.DisplayName,
                    TabDisplayName = option.TabDisplayName,
                    Group = CreateExportReference(option.Group),
                    TrackMove = CreateExportReference(option.TrackMove),
                    Model = option.Model?.CreateCacheSnapshot(),
                    FovExport = CreateExportReference(option.FovModel?.Export),
                    FovModel = option.FovModel?.CreateCacheSnapshot(),
                }).ToList(),
            ExtraTrackMoves = runtime.ExtraTrackMoves.Where(option => option.TrackMove is not null)
                .Select(option => CreateExportReference(option.TrackMove)).ToList(),
            DirectorTracks = runtime.DirectorTracks.Where(option => option.DirectorTrack is not null)
                .Select(option => new DialogueDirectorCache
                {
                    DisplayName = option.DisplayName,
                    DirectorTrack = CreateExportReference(option.DirectorTrack),
                    Cuts = option.Cuts.Select(cut => new DialogueDirectorCutCache
                    {
                        Time = cut.Time,
                        GroupName = cut.GroupName,
                        CameraTrack = CreateExportReference(cut.Camera?.TrackMove),
                        SwitchCameraTrack = CreateExportReference(cut.SwitchCameraTrack),
                        CameraActorTag = cut.CameraActorTag,
                        CameraActor = CreateExportReference(cut.CameraActor),
                        FallbackOrigin = cut.FallbackOrigin is { } fallbackOrigin
                            ? CreateOriginCache(fallbackOrigin)
                            : null,
                        FallbackFovDegrees = cut.FallbackFovDegrees,
                    }).ToList(),
                }).ToList(),
            CameraTracks = runtime.CameraTracks.Where(option => option.TrackMove is not null)
                .Select(option => CreateExportReference(option.TrackMove)).ToList(),
            GestureTracks = runtime.GestureTracks.Where(option => option.Track is not null)
                .Select(CaptureGestureTrack).ToList(),
            ActorTrackAssignments = runtime.ActorTrackAssignments
                .Where(pair => pair.Value?.TrackMove is not null)
                .ToDictionary(pair => pair.Key, pair => CreateExportReference(pair.Value.TrackMove),
                    StringComparer.OrdinalIgnoreCase),
            ActorGestureAssignments = runtime.ActorGestureAssignments
                .Where(pair => pair.Value?.Track is not null)
                .ToDictionary(pair => pair.Key, pair => CreateExportReference(pair.Value.Track),
                    StringComparer.OrdinalIgnoreCase),
            DirectionTracks = runtime.DirectionTracks.Select(track => new DialogueDirectionTrackCache
            {
                ActorTag = track.Actor.ActorTag,
                IsLookAt = track.IsLookAt,
                Keys = track.Keys.Select(key => new DialogueDirectionKeyCache
                {
                    Time = key.Time,
                    Enabled = key.Enabled,
                    TargetActorTag = key.TargetActorTag,
                    TargetStageNode = key.TargetStageNode,
                    OrientationOffset = key.OrientationOffset,
                }).ToList(),
            }).ToList(),
            FaceOnlyVoEvents = runtime.FaceOnlyVoEvents.Select(faceOnlyVo =>
            {
                int nodeIndex = faceOnlyVo.Node.IsReply
                    ? dialogueNodePreview.Conversation.ReplyList.IndexOf(faceOnlyVo.Node)
                    : dialogueNodePreview.Conversation.EntryList.IndexOf(faceOnlyVo.Node);
                return new DialogueFaceOnlyVoCache
                {
                    StartTime = faceOnlyVo.StartTime,
                    Track = CreateExportReference(faceOnlyVo.Track),
                    Group = CreateExportReference(faceOnlyVo.Group),
                    NodeIsReply = faceOnlyVo.Node.IsReply,
                    NodeIndex = nodeIndex,
                    LineStrRef = faceOnlyVo.Node.LineStrRef,
                    ActorTag = faceOnlyVo.Actor?.ActorTag,
                };
            }).ToList(),
            DialogueAudio = CreateExportReference(runtime.DialogueAudio),
            StartActorOrigins = runtime.StartActorOrigins.ToDictionary(pair => pair.Key,
                pair => CreateOriginCache(pair.Value), StringComparer.OrdinalIgnoreCase),
            EndActorOrigins = runtime.EndActorOrigins.ToDictionary(pair => pair.Key,
                pair => CreateOriginCache(pair.Value), StringComparer.OrdinalIgnoreCase),
            ActorOriginOverrides = runtime.ActorOriginOverrides.ToDictionary(pair => pair.Key,
                pair => CreateOriginCache(pair.Value), StringComparer.OrdinalIgnoreCase),
            StartActorGesturePoses = runtime.StartActorGesturePoses.ToDictionary(pair => pair.Key,
                pair => pair.Value.Select(DialogueMatrixCache.FromMatrix).ToList(), StringComparer.OrdinalIgnoreCase),
            EndActorGesturePoses = runtime.EndActorGesturePoses.ToDictionary(pair => pair.Key,
                pair => pair.Value.Select(DialogueMatrixCache.FromMatrix).ToList(), StringComparer.OrdinalIgnoreCase),
            HasPendingPreviewChanges = runtime.HasPendingPreviewChanges,
        };
    }

    private static DialogueGestureTrackCache CaptureGestureTrack(GestureTrackOption option) => new()
    {
        DisplayName = option.DisplayName,
        Status = option.Status,
        Group = CreateExportReference(option.Group),
        Track = CreateExportReference(option.Track),
        StartingPose = option.StartingPose?.AnimationExport is null ? null : new DialogueGestureStartingPoseCache
        {
            Animation = CreateExportReference(option.StartingPose.AnimationExport),
            Settings = CaptureGestureSettings(option.StartingPose.Settings),
        },
        Timeline = option.Timeline.Where(clip => clip.AnimationExport is not null)
            .Select(clip => new DialogueGestureClipCache
            {
                Animation = CreateExportReference(clip.AnimationExport),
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
                IsTransition = clip.IsTransition,
                UseMotionBoneMask = clip.UseMotionBoneMask,
            }).ToList(),
    };

    private static DialogueGestureSettingsCache CaptureGestureSettings(
        GesturePreviewExportLoader.GesturePlaybackSettings settings) => settings is null ? null : new()
    {
        PlayRate = settings.PlayRate,
        StartOffset = settings.StartOffset,
        EndOffset = settings.EndOffset,
        StartBlendDuration = settings.StartBlendDuration,
        EndBlendDuration = settings.EndBlendDuration,
        Weight = settings.Weight,
        TransitionBlendTime = settings.TransitionBlendTime,
        InvalidData = settings.InvalidData,
        OneShotAnimation = settings.OneShotAnimation,
        ChainToPrevious = settings.ChainToPrevious,
        PlayUntilNext = settings.PlayUntilNext,
        TerminateAllGestures = settings.TerminateAllGestures,
        UseDynamicAnimationSets = settings.UseDynamicAnimationSets,
        SnapToPose = settings.SnapToPose,
        PoseFilter = settings.PoseFilter,
        Pose = settings.Pose,
        GestureFilter = settings.GestureFilter,
        Gesture = settings.Gesture,
        ChainedGestures = settings.ChainedGestures,
    };

    private bool TryRestoreDialogueCachePreset(DialogueCachePreset preset, out string error)
    {
        error = null;
        if (!IsDialogueCachePresetCompatible(preset))
        {
            error = "The cache identity does not match this PCC, dialogue, starting node, or conversation tree.";
            return false;
        }

        PauseDialogueTimeline();
        dialogueRuntimeCache.Clear();
        dialogueSceneShopRuntimeCache.Clear();
        dialogueNodeInterpDataCache.Clear();
        dialogueResolvedExportCache.Clear();
        buildingDialogueRuntimeCache = true;
        suppressDialogueCacheEditTracking = true;
        loadingDialogueTimelineSegment = true;
        DialogueTimelinePanel.IsEnabled = false;
        DialogueCacheLoadingOverlay.Visibility = Visibility.Visible;
        DialogueCacheLoadingText.Text = $"Loading saved cache '{preset.Label}'...";
        SceneViewer.Visibility = Visibility.Hidden;
        bool completed = false;
        try
        {
            LoadDialoguePreviewFaceFxAssets();
            var nodePresets = new Dictionary<DialogueNodeReference, DialogueCacheNodePreset>();
            foreach (DialogueCacheNodePreset node in preset.Nodes)
            {
                if (!nodePresets.TryAdd(new DialogueNodeReference(node.IsReply, node.NodeIndex), node))
                {
                    throw new InvalidDataException("The saved cache contains duplicate dialogue nodes.");
                }
            }
            foreach (DialogueTimelineSegment segment in dialogueTimelineSegments)
            {
                if (!nodePresets.TryGetValue(segment.Reference, out DialogueCacheNodePreset nodePreset))
                {
                    throw new InvalidDataException($"{segment.NodeLabel} is missing from the saved cache.");
                }
                IReadOnlyList<ExportEntry> interpDatas = nodePreset.InterpDatas
                    .Select(reference => ResolveExportReference(reference, required: true)).ToArray();
                dialogueNodeInterpDataCache[segment.Node] = interpDatas;
                var sceneShopGroups = new Dictionary<ExportEntry, IReadOnlyList<ExportEntry>>();
                foreach (ExportEntry interpData in interpDatas)
                {
                    sceneShopGroups.TryAdd(interpData, GetSceneShopGroups(interpData).ToArray());
                }
                IReadOnlyList<DialogueCacheNodePreset> cachedVariants = nodePreset.SceneShopVariants is { Count: > 0 }
                    ? nodePreset.SceneShopVariants
                    : [nodePreset];
                var runtimeVariants = new Dictionary<string, DialogueSegmentRuntime>(StringComparer.Ordinal);
                foreach (DialogueCacheNodePreset cachedVariant in cachedVariants)
                {
                    foreach (ExportEntry interpData in interpDatas)
                    {
                        dialogueSceneShopSelections.Remove(
                            GetDialogueSceneShopSelectionKey(segment, interpData));
                    }
                    var selections = new Dictionary<int, int>();
                    foreach (PackageExportReference selectionReference in cachedVariant.SceneShopSelections ?? [])
                    {
                        ExportEntry sceneGroup = ResolveExportReference(selectionReference, required: true);
                        ExportEntry interpData = interpDatas.FirstOrDefault(candidate =>
                            sceneShopGroups[candidate].Any(scene => IsSameExport(scene, sceneGroup)));
                        if (interpData is null)
                        {
                            throw new InvalidDataException($"{segment.NodeLabel} has a SceneShop selection that no longer belongs to its InterpData.");
                        }
                        selections[interpData.UIndex] = sceneGroup.UIndex;
                        dialogueSceneShopSelections[GetDialogueSceneShopSelectionKey(segment, interpData)] =
                            sceneGroup.UIndex;
                    }
                    dialogueNodePreview = dialogueNodePreview with
                    {
                        Node = segment.Node,
                        VoStartTime = interpDatas.Select(interpData => GetDialoguePreviewVoStartTime(interpData,
                                GetSelectedSceneShopGroup(interpData, segment))).Where(time => time > 0)
                            .DefaultIfEmpty(0).Min(),
                    };
                    runtimeVariants[GetDialogueSceneShopRuntimeKey(selections)] =
                        RestoreDialogueCacheNode(segment, cachedVariant);
                }
                dialogueSceneShopRuntimeCache[segment] = runtimeVariants;
                dialogueRuntimeCache[segment] = runtimeVariants.Values.First();
            }

            dialogueSceneShopSelections.Clear();
            updatingDialogueSceneShopControls = true;
            try
            {
                foreach (DialogueSceneShopChoice choice in dialogueSceneShopChoicesByInterpData.Values)
                {
                    choice.SelectedOption = null;
                }
            }
            finally
            {
                updatingDialogueSceneShopControls = false;
            }
            UpdateDialogueSceneShopAwaitingStates();
            // Actor assignments are revalidated while each node is restored (for example, old
            // presets may have cached Owner or Player against a camera TrackMove). Start/end origins are
            // derived state, so serialized snapshots based on an invalid assignment must not be
            // reused. Re-project them from the already-loaded cache; no PCC, curve, or animation
            // assets are rebuilt here.
            BuildDialogueRuntimeActorSnapshots();

            activeDialogueTimelineSegment = null;
            activeDialogueSegmentRuntime = null;
            ResetDialogueTimelineActorGestures();
            loadedDialogueCachePreset = preset;
            completed = true;
            FileInfo sourceInfo = new(preset.SourceFilePath);
            bool sourceChanged = sourceInfo.Exists
                                 && (sourceInfo.Length != preset.SourceFileSize
                                     || sourceInfo.LastWriteTimeUtc > preset.SourceLastWriteUtc.AddSeconds(1));
            SceneStatus = sourceChanged
                ? $"Loaded '{preset.Label}'. The source PCC changed after this cache was saved; export references were revalidated."
                : $"Loaded dialogue cache preset '{preset.Label}'.";
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                          or InvalidDataException or InvalidOperationException
                                          or JsonException)
        {
            dialogueRuntimeCache.Clear();
            dialogueSceneShopRuntimeCache.Clear();
            dialogueNodeInterpDataCache.Clear();
            activeDialogueTimelineSegment = null;
            activeDialogueSegmentRuntime = null;
            error = exception.Message;
            return false;
        }
        finally
        {
            loadingDialogueTimelineSegment = false;
            buildingDialogueRuntimeCache = false;
            suppressDialogueCacheEditTracking = false;
            DialogueTimelinePanel.IsEnabled = completed;
            DialogueCacheLoadingOverlay.Visibility = completed ? Visibility.Collapsed : Visibility.Visible;
            SceneViewer.Visibility = completed ? Visibility.Visible : Visibility.Hidden;
            UpdateDialogueNodeCommitButton();
        }
    }

    private DialogueSegmentRuntime RestoreDialogueCacheNode(DialogueTimelineSegment segment,
        DialogueCacheNodePreset preset)
    {
        var trackMoves = new List<TrackMovePlaybackOption>();
        var trackMovesByReference = new Dictionary<string, TrackMovePlaybackOption>(StringComparer.OrdinalIgnoreCase);
        var fovModelsByReference = new Dictionary<string, CurveEditor3DFovModel>(StringComparer.OrdinalIgnoreCase);
        foreach (DialogueTrackMoveCache cachedTrack in preset.TrackMoves)
        {
            ExportEntry trackExport = ResolveExportReference(cachedTrack.TrackMove, required: true);
            var trackModel = new CurveEditor3DModel { AutoCommit = false };
            trackModel.LoadCacheSnapshot(trackExport, cachedTrack.Model ?? throw new InvalidDataException(
                $"{segment.NodeLabel} is missing a TrackMove curve snapshot."));
            trackModel.Changed += Model_Changed;
            CurveEditor3DFovModel fovModel = null;
            if (cachedTrack.FovExport is not null)
            {
                string fovKey = GetExportReferenceKey(cachedTrack.FovExport);
                if (!fovModelsByReference.TryGetValue(fovKey, out fovModel))
                {
                    ExportEntry fovExport = ResolveExportReference(cachedTrack.FovExport, required: true);
                    fovModel = new CurveEditor3DFovModel { AutoCommit = false };
                    fovModel.LoadCacheSnapshot(fovExport, cachedTrack.FovModel
                        ?? throw new InvalidDataException($"{segment.NodeLabel} is missing an FOV curve snapshot."));
                    fovModel.Changed += FovModel_Changed;
                    fovModelsByReference[fovKey] = fovModel;
                }
            }
            var option = new TrackMovePlaybackOption
            {
                DisplayName = cachedTrack.DisplayName,
                TabDisplayName = cachedTrack.TabDisplayName,
                Group = ResolveExportReference(cachedTrack.Group, required: true),
                TrackMove = trackExport,
                Model = trackModel,
                FovModel = fovModel,
            };
            trackMoves.Add(option);
            trackMovesByReference[GetExportReferenceKey(cachedTrack.TrackMove)] = option;
        }

        TrackMovePlaybackOption FindTrack(PackageExportReference reference)
        {
            if (reference is null)
            {
                return null;
            }
            if (!trackMovesByReference.TryGetValue(GetExportReferenceKey(reference), out TrackMovePlaybackOption option))
            {
                throw new InvalidDataException($"{segment.NodeLabel} is missing cached TrackMove {reference.InstancedFullPath}.");
            }
            return option;
        }

        var gestureTracks = preset.GestureTracks.Select(RestoreGestureTrack).ToArray();
        var gesturesByReference = gestureTracks.ToDictionary(option => GetExportReferenceKey(CreateExportReference(option.Track)),
            StringComparer.OrdinalIgnoreCase);
        GestureTrackOption FindGesture(PackageExportReference reference)
        {
            if (reference is null)
            {
                return null;
            }
            if (!gesturesByReference.TryGetValue(GetExportReferenceKey(reference), out GestureTrackOption option))
            {
                throw new InvalidDataException($"{segment.NodeLabel} is missing cached gesture {reference.InstancedFullPath}.");
            }
            return option;
        }
        var faceOnlyVoEvents = preset.FaceOnlyVoEvents.Select(item =>
        {
            ExportEntry track = ResolveExportReference(item.Track, required: true);
            DialogueNodeExtended node = item.NodeIndex >= 0
                ? GetDialogueNode(item.NodeIsReply, item.NodeIndex)
                : ResolveCachedFaceOnlyVoNode(track, item.StartTime, item.LineStrRef);
            return new FaceOnlyVoEvent(item.StartTime, track,
                ResolveExportReference(item.Group, required: true), node, FindPreviewActorByTag(item.ActorTag));
        }).Where(item => item.Node is not null && item.Actor is not null).ToArray();
        PreviewActorConfiguration speakingActor = FindPreviewActorByTag(segment.Node.SpeakerTag?.SpeakerName);
        DialogueFaceFxBinding mainFaceFx = CreateDialogueFaceFxBinding(segment.Node, speakingActor,
            dialogueNodePreview.VoStartTime);
        var fovoFaceFx = faceOnlyVoEvents.Select(item => new
            {
                Event = item,
                Binding = CreateDialogueFaceFxBinding(item.Node, item.Actor, item.StartTime),
            })
            .Where(item => item.Binding is not null)
            .ToDictionary(item => item.Event, item => item.Binding);
        var runtime = new DialogueSegmentRuntime
        {
            Segment = segment,
            PrimaryTrackMove = FindTrack(preset.PrimaryTrackMove),
            TrackMoves = trackMoves,
            ExtraTrackMoves = preset.ExtraTrackMoves.Select(FindTrack).Where(option => option is not null)
                .Prepend(TrackMovePlaybackOption.None).ToArray(),
            DirectorTracks = preset.DirectorTracks.Select(director => new DirectorPlaybackOption
                {
                    DisplayName = director.DisplayName,
                    DirectorTrack = ResolveExportReference(director.DirectorTrack, required: true),
                    Cuts = director.Cuts.Select(cut => new DirectorCameraCut
                    {
                        Time = cut.Time,
                        GroupName = cut.GroupName,
                        Camera = FindTrack(cut.CameraTrack),
                        SwitchCameraTrack = ResolveExportReference(cut.SwitchCameraTrack,
                            required: cut.SwitchCameraTrack is not null),
                        CameraActorTag = cut.CameraActorTag,
                        CameraActor = ResolveExportReference(cut.CameraActor, required: false),
                        FallbackOrigin = cut.FallbackOrigin is null
                            ? null
                            : new CameraOrigin(cut.FallbackOrigin.Location, cut.FallbackOrigin.Rotation),
                        FallbackFovDegrees = cut.FallbackFovDegrees,
                    }).ToArray(),
                }).Prepend(DirectorPlaybackOption.None).ToArray(),
            CameraTracks = preset.CameraTracks.Select(FindTrack)
                .Where(option => option is not null)
                // Older presets only recorded director/Cam*-named tracks as cameras. FOV is
                // authored on camera groups such as E10's `pcam`, so use it to repair their
                // classification before validating Owner/Player assignments.
                .Concat(trackMoves.Where(option => IsCameraTrackGroup(option.Group,
                    option.FovModel is not null)))
                .DistinctBy(option => (option.TrackMove.FileRef, option.TrackMove.UIndex))
                .ToArray(),
            GestureTracks = gestureTracks.Prepend(GestureTrackOption.None).ToArray(),
            ActorTrackAssignments = preset.ActorTrackAssignments
                .Select(pair => (pair.Key, Track: FindTrack(pair.Value)))
                .Where(pair => pair.Track is not null)
                .ToDictionary(pair => pair.Key, pair => pair.Track, StringComparer.OrdinalIgnoreCase),
            ActorGestureAssignments = preset.ActorGestureAssignments
                .Select(pair => (pair.Key, Gesture: FindGesture(pair.Value)))
                .Where(pair => pair.Gesture is not null)
                .ToDictionary(pair => pair.Key, pair => pair.Gesture, StringComparer.OrdinalIgnoreCase),
            DirectionTracks = preset.DirectionTracks.Select(track => new ActorDirectionTrack(
                FindPreviewActorByTag(track.ActorTag), track.IsLookAt,
                track.Keys.Select(key => new ActorDirectionKey(key.Time, key.Enabled, key.TargetActorTag,
                    key.TargetStageNode, key.OrientationOffset)).ToArray()))
                .Where(track => track.Actor is not null).ToArray(),
            FaceOnlyVoEvents = faceOnlyVoEvents,
            DialogueAudio = ResolveExportReference(preset.DialogueAudio, required: preset.DialogueAudio is not null),
            MainFaceFx = mainFaceFx,
            FaceOnlyVoFaceFx = fovoFaceFx,
            HasPendingPreviewChanges = preset.HasPendingPreviewChanges,
        };
        CopyOrigins(preset.StartActorOrigins, runtime.StartActorOrigins);
        CopyOrigins(preset.EndActorOrigins, runtime.EndActorOrigins);
        CopyOrigins(preset.ActorOriginOverrides, runtime.ActorOriginOverrides);
        CopyPoses(preset.StartActorGesturePoses, runtime.StartActorGesturePoses);
        CopyPoses(preset.EndActorGesturePoses, runtime.EndActorGesturePoses);
        RepairMissingActorAssignments(runtime);
        return runtime;
    }

    private void RepairMissingActorAssignments(DialogueSegmentRuntime runtime)
    {
        ExportEntry[] cameraTrackMoves = runtime.CameraTracks
            .Where(option => option?.TrackMove is not null)
            .Select(option => option.TrackMove)
            .ToArray();
        foreach (PreviewActorConfiguration actor in previewActors)
        {
            if (runtime.ActorTrackAssignments.TryGetValue(actor.ActorTag,
                    out TrackMovePlaybackOption assignedTrackMove)
                && (!IsEligibleActorTrackMove(assignedTrackMove.TrackMove, cameraTrackMoves)
                    || !IsEligibleActorTrackGroup(assignedTrackMove.Group, actor.ActorTag)))
            {
                // Camera groups can share a stage transform with Owner/Player. That makes the
                // transform useful as an actor-tag alias, but it must never attach the actor to
                // the camera spline. This also repairs presets saved before the distinction was
                // enforced.
                runtime.ActorTrackAssignments.Remove(actor.ActorTag);
            }

            if (!runtime.ActorTrackAssignments.ContainsKey(actor.ActorTag))
            {
                TrackMovePlaybackOption trackMove = runtime.TrackMoves
                    .Where(option => option?.TrackMove is not null)
                    .Where(option => IsEligibleActorTrackMove(option.TrackMove, cameraTrackMoves))
                    .Where(option => IsEligibleActorTrackGroup(option.Group, actor.ActorTag))
                    .Select(option => new
                    {
                        Option = option,
                        Score = GetActorGroupMatchScore(option.Group, actor.ActorTag),
                    })
                    .Where(candidate => candidate.Score > 0)
                    .OrderByDescending(candidate => candidate.Score)
                    .ThenByDescending(candidate => GetAuthoredMovementRank(candidate.Option))
                    .Select(candidate => candidate.Option)
                    .FirstOrDefault();
                if (trackMove is not null)
                {
                    runtime.ActorTrackAssignments[actor.ActorTag] = trackMove;
                }
            }

            if (!runtime.ActorGestureAssignments.ContainsKey(actor.ActorTag))
            {
                GestureTrackOption gesture = runtime.GestureTracks
                    .Where(option => option?.Track is not null)
                    .Select(option => new
                    {
                        Option = option,
                        Score = GetGestureActorMatchScore(option, actor.ActorTag),
                    })
                    .Where(candidate => candidate.Score > 0)
                    .OrderByDescending(candidate => candidate.Score)
                    .Select(candidate => candidate.Option)
                    .FirstOrDefault();
                if (gesture is not null)
                {
                    runtime.ActorGestureAssignments[actor.ActorTag] = gesture;
                }
            }
        }
    }

    private GestureTrackOption RestoreGestureTrack(DialogueGestureTrackCache cached)
    {
        GesturePreviewExportLoader.GestureAnimationItem startingPose = cached.StartingPose?.Animation is null
            ? null
            : new GesturePreviewExportLoader.GestureAnimationItem
            {
                AnimationExport = ResolveExportReference(cached.StartingPose.Animation, required: true),
                Settings = RestoreGestureSettings(cached.StartingPose.Settings),
            };
        return new GestureTrackOption
        {
            DisplayName = cached.DisplayName,
            Status = cached.Status,
            Group = ResolveExportReference(cached.Group, required: true),
            Track = ResolveExportReference(cached.Track, required: true),
            StartingPose = startingPose,
            Timeline = cached.Timeline.Select(clip => new AnimationPreviewControl.AnimationTimelineClip
            {
                AnimationExport = ResolveExportReference(clip.Animation, required: true),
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
                IsTransition = clip.IsTransition,
                UseMotionBoneMask = clip.UseMotionBoneMask,
            }).ToArray(),
        };
    }

    private static GesturePreviewExportLoader.GesturePlaybackSettings RestoreGestureSettings(
        DialogueGestureSettingsCache settings) => settings is null ? null : new()
    {
        PlayRate = settings.PlayRate,
        StartOffset = settings.StartOffset,
        EndOffset = settings.EndOffset,
        StartBlendDuration = settings.StartBlendDuration,
        EndBlendDuration = settings.EndBlendDuration,
        Weight = settings.Weight,
        TransitionBlendTime = settings.TransitionBlendTime,
        InvalidData = settings.InvalidData,
        OneShotAnimation = settings.OneShotAnimation,
        ChainToPrevious = settings.ChainToPrevious,
        PlayUntilNext = settings.PlayUntilNext,
        TerminateAllGestures = settings.TerminateAllGestures,
        UseDynamicAnimationSets = settings.UseDynamicAnimationSets,
        SnapToPose = settings.SnapToPose,
        PoseFilter = settings.PoseFilter,
        Pose = settings.Pose,
        GestureFilter = settings.GestureFilter,
        Gesture = settings.Gesture,
        ChainedGestures = settings.ChainedGestures,
    };

    private DialogueNodeExtended GetDialogueNode(bool isReply, int index)
    {
        IReadOnlyList<DialogueNodeExtended> nodes = isReply
            ? dialogueNodePreview.Conversation.ReplyList
            : dialogueNodePreview.Conversation.EntryList;
        return index >= 0 && index < nodes.Count ? nodes[index] : null;
    }

    private DialogueNodeExtended ResolveCachedFaceOnlyVoNode(ExportEntry track, float startTime, int lineStrRef)
    {
        ArrayProperty<StructProperty> trackKeys = track?.GetProperty<ArrayProperty<StructProperty>>("m_aTrackKeys");
        ArrayProperty<StructProperty> voKeys = track?.GetProperty<ArrayProperty<StructProperty>>("m_aFOVOKeys");
        int count = Math.Min(trackKeys?.Count ?? 0, voKeys?.Count ?? 0);
        for (int index = 0; index < count; index++)
        {
            float keyTime = trackKeys[index].GetProp<FloatProperty>("fTime")?.Value ?? 0;
            int keyLineStrRef = voKeys[index].GetProp<IntProperty>("nLineStrRef")?.Value ?? 0;
            if (MathF.Abs(keyTime - startTime) > 0.0001f || keyLineStrRef != lineStrRef)
            {
                continue;
            }
            int conversationIndex = voKeys[index].GetProp<ObjectProperty>("pConversation")?.Value ?? 0;
            return ResolveFaceOnlyVoNode(track.FileRef.GetEntry(conversationIndex), lineStrRef);
        }
        return null;
    }

    private static PackageExportReference CreateExportReference(ExportEntry export) => export is null ? null : new()
    {
        PackagePath = export.FileRef.FilePath,
        UIndex = export.UIndex,
        InstancedFullPath = export.InstancedFullPath,
        ClassName = export.ClassName,
    };

    private static string GetExportReferenceKey(PackageExportReference reference) => reference is null
        ? string.Empty
        : $"{reference.PackagePath}|{reference.UIndex}";

    private ExportEntry ResolveExportReference(PackageExportReference reference, bool required)
    {
        if (reference is null)
        {
            if (required)
            {
                throw new InvalidDataException("The cache is missing a required export reference.");
            }
            return null;
        }

        string referenceKey = GetExportReferenceKey(reference);
        if (dialogueResolvedExportCache.TryGetValue(referenceKey, out ExportEntry cachedExport))
        {
            return cachedExport;
        }

        IMEPackage package = null;
        if (string.Equals(dialoguePreviewWorkingPackage?.FilePath, reference.PackagePath,
                StringComparison.OrdinalIgnoreCase))
        {
            package = dialoguePreviewWorkingPackage;
        }
        else if (string.Equals(ActiveDialogueActorConfiguration?.Conversation?.Export?.FileRef?.FilePath,
                     reference.PackagePath, StringComparison.OrdinalIgnoreCase))
        {
            package = ActiveDialogueActorConfiguration.Conversation.Export.FileRef;
        }
        else
        {
            for (int index = 0; index < levelPackages.Count; index++)
            {
                if (string.Equals(levelPackages[index].FilePath, reference.PackagePath,
                        StringComparison.OrdinalIgnoreCase))
                {
                    package = levelPackages[index];
                    break;
                }
            }
        }
        package ??= previewActorGesturePackageCache.GetCachedPackage(reference.PackagePath);
        if (package is null || !package.IsUExport(reference.UIndex))
        {
            if (required)
            {
                throw new InvalidDataException($"Cached export {reference.UIndex} could not be resolved from {reference.PackagePath}.");
            }
            return null;
        }

        ExportEntry export = package.GetUExport(reference.UIndex);
        if ((!string.IsNullOrWhiteSpace(reference.ClassName)
             && !string.Equals(export.ClassName, reference.ClassName, StringComparison.OrdinalIgnoreCase))
            || (!string.IsNullOrWhiteSpace(reference.InstancedFullPath)
                && !string.Equals(export.InstancedFullPath, reference.InstancedFullPath,
                    StringComparison.OrdinalIgnoreCase)))
        {
            if (required)
            {
                throw new InvalidDataException($"Cached export {reference.UIndex} no longer matches {reference.InstancedFullPath}.");
            }
            return null;
        }
        dialogueResolvedExportCache[referenceKey] = export;
        return export;
    }

    private static DialogueOriginCache CreateOriginCache(CameraOrigin origin) => new()
    {
        Location = origin.Location,
        Rotation = origin.Rotation,
    };

    private static void CopyOrigins(IReadOnlyDictionary<string, DialogueOriginCache> source,
        IDictionary<string, CameraOrigin> destination)
    {
        foreach ((string actorTag, DialogueOriginCache origin) in source)
        {
            destination[actorTag] = new CameraOrigin(origin.Location, origin.Rotation);
        }
    }

    private static void CopyPoses(IReadOnlyDictionary<string, List<DialogueMatrixCache>> source,
        IDictionary<string, Matrix4x4[]> destination)
    {
        foreach ((string actorTag, List<DialogueMatrixCache> pose) in source)
        {
            destination[actorTag] = pose.Select(matrix => matrix.ToMatrix()).ToArray();
        }
    }

    private void SaveDialogueCachePresetInteractively()
    {
        string suggestedLabel = dialogueNodePreview?.Conversation?.ConvName;
        string label = PromptDialog.Prompt(Window.GetWindow(this), "Cache label:",
            "Save Dialogue Cache Preset", suggestedLabel)?.Trim();
        if (string.IsNullOrWhiteSpace(label))
        {
            return;
        }

        try
        {
            SaveDialogueCachePreset(label);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                          or InvalidOperationException or InvalidDataException)
        {
            MessageBox.Show(Window.GetWindow(this), $"Unable to save the dialogue cache: {exception.Message}",
                "Save Dialogue Cache", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ResetTrackPlaybackOptionsForCachedNode()
    {
        UnregisterKeyframes();
        primaryTrackMove = null;
        availableTrackMoves.Clear();
        availableExtraTrackMoves.Clear();
        availableExtraTrackMoves.Add(TrackMovePlaybackOption.None);
        availableDirectorTracks.Clear();
        availableDirectorTracks.Add(DirectorPlaybackOption.None);
        dialoguePreviewCameraActors.Clear();
        previewActorTrackAssignments.Clear();
        characterTrackMoves.Clear();
        cameraTrackMoves.Clear();
        selectedExtraTrackMove = TrackMovePlaybackOption.None;
        selectedDirectorPlayback = DirectorPlaybackOption.None;
        playExtraTrackMove = false;
        playDirectorMulticam = false;
    }

    private DialogueSegmentRuntime CaptureDialogueSegmentRuntime(DialogueTimelineSegment segment)
    {
        var clonedTrackMoves = new List<TrackMovePlaybackOption>();
        var trackMovesByExport = new Dictionary<int, TrackMovePlaybackOption>();
        var fovModelsByExport = new Dictionary<int, CurveEditor3DFovModel>();
        foreach (TrackMovePlaybackOption source in availableTrackMoves)
        {
            var trackModel = new CurveEditor3DModel { AutoCommit = false };
            trackModel.Load(source.TrackMove);
            trackModel.Changed += Model_Changed;
            CurveEditor3DFovModel fovModel = null;
            if (source.FovModel?.Export is { } fovExport)
            {
                if (!fovModelsByExport.TryGetValue(fovExport.UIndex, out fovModel))
                {
                    fovModel = new CurveEditor3DFovModel { AutoCommit = false };
                    fovModel.Load(fovExport);
                    fovModel.Changed += FovModel_Changed;
                    fovModelsByExport[fovExport.UIndex] = fovModel;
                }
            }
            var clone = new TrackMovePlaybackOption
            {
                DisplayName = source.DisplayName,
                TabDisplayName = source.TabDisplayName,
                Group = source.Group,
                TrackMove = source.TrackMove,
                Model = trackModel,
                FovModel = fovModel,
            };
            clonedTrackMoves.Add(clone);
            trackMovesByExport[source.TrackMove.UIndex] = clone;
        }

        TrackMovePlaybackOption Remap(TrackMovePlaybackOption source) =>
            source?.TrackMove is { } export ? trackMovesByExport.GetValueOrDefault(export.UIndex) : null;

        var clonedDirectors = availableDirectorTracks
            .Where(option => option.DirectorTrack is not null)
            .Select(option => new DirectorPlaybackOption
            {
                DisplayName = option.DisplayName,
                DirectorTrack = option.DirectorTrack,
                Cuts = option.Cuts.Select(cut => new DirectorCameraCut
                {
                    Time = cut.Time,
                    GroupName = cut.GroupName,
                    Camera = Remap(cut.Camera),
                    SwitchCameraTrack = cut.SwitchCameraTrack,
                    CameraActorTag = cut.CameraActorTag,
                    CameraActor = cut.CameraActor,
                    FallbackOrigin = cut.FallbackOrigin,
                    FallbackFovDegrees = cut.FallbackFovDegrees,
                }).ToArray(),
            })
            .Prepend(DirectorPlaybackOption.None)
            .ToArray();
        var clonedExtras = availableExtraTrackMoves
            .Where(option => option.TrackMove is not null)
            .Select(Remap)
            .Where(option => option is not null)
            .Prepend(TrackMovePlaybackOption.None)
            .ToArray();
        var actorTracks = previewActorTrackAssignments
            .Where(pair => Remap(pair.Value) is not null)
            .ToDictionary(pair => pair.Key.ActorTag, pair => Remap(pair.Value), StringComparer.OrdinalIgnoreCase);
        var actorGestures = previewActorGestureAssignments
            .ToDictionary(pair => pair.Key.ActorTag, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
        PreviewActorConfiguration speakingActor = previewActors.FirstOrDefault(IsDialogueNodeSpeaker);
        DialogueFaceFxBinding mainFaceFx = CreateDialogueFaceFxBinding(segment.Node, speakingActor,
            dialogueNodePreview.VoStartTime);
        var fovoFaceFx = faceOnlyVoEvents
            .Select(faceOnlyVo => new
            {
                Event = faceOnlyVo,
                Binding = CreateDialogueFaceFxBinding(faceOnlyVo.Node, faceOnlyVo.Actor, faceOnlyVo.StartTime)
            })
            .Where(item => item.Binding is not null)
            .ToDictionary(item => item.Event, item => item.Binding);

        return new DialogueSegmentRuntime
        {
            Segment = segment,
            PrimaryTrackMove = Remap(primaryTrackMove),
            TrackMoves = clonedTrackMoves,
            ExtraTrackMoves = clonedExtras,
            DirectorTracks = clonedDirectors,
            CameraTracks = dialoguePreviewCameraActors.Select(Remap).Where(option => option is not null).ToArray(),
            GestureTracks = availableGestureTracks.ToArray(),
            ActorTrackAssignments = actorTracks,
            ActorGestureAssignments = actorGestures,
            DirectionTracks = actorDirectionTracks.ToArray(),
            FaceOnlyVoEvents = faceOnlyVoEvents.ToArray(),
            DialogueAudio = GetDialogueNodeAudio(segment.Node),
            MainFaceFx = mainFaceFx,
            FaceOnlyVoFaceFx = fovoFaceFx,
        };
    }

    private DialogueSegmentRuntime MergeDialogueSegmentRuntimes(DialogueTimelineSegment segment,
        IReadOnlyList<DialogueSegmentRuntime> interpRuntimes)
    {
        var actorTracks = new Dictionary<string, TrackMovePlaybackOption>(StringComparer.OrdinalIgnoreCase);
        var actorGestures = new Dictionary<string, GestureTrackOption>(StringComparer.OrdinalIgnoreCase);
        foreach (DialogueSegmentRuntime runtime in interpRuntimes)
        {
            foreach ((string actorTag, TrackMovePlaybackOption trackMove) in runtime.ActorTrackAssignments)
            {
                if (!actorTracks.TryGetValue(actorTag, out TrackMovePlaybackOption existing)
                    || GetActorGroupMatchScore(trackMove.Group, actorTag)
                       > GetActorGroupMatchScore(existing.Group, actorTag)
                    || GetActorGroupMatchScore(trackMove.Group, actorTag)
                       == GetActorGroupMatchScore(existing.Group, actorTag)
                    && GetAuthoredMovementRank(trackMove) > GetAuthoredMovementRank(existing))
                {
                    actorTracks[actorTag] = trackMove;
                }
            }
            foreach ((string actorTag, GestureTrackOption gesture) in runtime.ActorGestureAssignments)
            {
                if (!actorGestures.TryGetValue(actorTag, out GestureTrackOption existing)
                    || GetGestureActorMatchScore(gesture, actorTag)
                       > GetGestureActorMatchScore(existing, actorTag))
                {
                    actorGestures[actorTag] = gesture;
                }
            }
        }

        IReadOnlyList<TrackMovePlaybackOption> trackMoves = interpRuntimes
            .SelectMany(runtime => runtime.TrackMoves)
            .DistinctBy(option => (option.TrackMove.FileRef, option.TrackMove.UIndex))
            .ToArray();
        IReadOnlyList<TrackMovePlaybackOption> extraTrackMoves = interpRuntimes
            .SelectMany(runtime => runtime.ExtraTrackMoves)
            .Where(option => option.TrackMove is not null)
            .DistinctBy(option => (option.TrackMove.FileRef, option.TrackMove.UIndex))
            .Prepend(TrackMovePlaybackOption.None)
            .ToArray();
        IReadOnlyList<DirectorPlaybackOption> directorTracks = interpRuntimes
            .SelectMany(runtime => runtime.DirectorTracks)
            .Where(option => option.DirectorTrack is not null)
            .DistinctBy(option => (option.DirectorTrack.FileRef, option.DirectorTrack.UIndex))
            .Prepend(DirectorPlaybackOption.None)
            .ToArray();
        IReadOnlyList<GestureTrackOption> gestureTracks = interpRuntimes
            .SelectMany(runtime => runtime.GestureTracks)
            .Where(option => option.Track is not null)
            .DistinctBy(option => (option.Track.FileRef, option.Track.UIndex))
            .Prepend(GestureTrackOption.None)
            .ToArray();
        IReadOnlyList<FaceOnlyVoEvent> fovoEvents = interpRuntimes
            .SelectMany(runtime => runtime.FaceOnlyVoEvents)
            .DistinctBy(faceOnlyVo => (faceOnlyVo.Track.FileRef, faceOnlyVo.Track.UIndex, faceOnlyVo.StartTime,
                faceOnlyVo.Node.LineStrRef))
            .OrderBy(faceOnlyVo => faceOnlyVo.StartTime)
            .ToArray();
        var fovoFaceFx = interpRuntimes
            .SelectMany(runtime => runtime.FaceOnlyVoFaceFx)
            .GroupBy(pair => pair.Key)
            .ToDictionary(group => group.Key, group => group.First().Value);

        return new DialogueSegmentRuntime
        {
            Segment = segment,
            PrimaryTrackMove = interpRuntimes.Select(runtime => runtime.PrimaryTrackMove)
                .FirstOrDefault(option => option is not null),
            TrackMoves = trackMoves,
            ExtraTrackMoves = extraTrackMoves,
            DirectorTracks = directorTracks,
            CameraTracks = interpRuntimes.SelectMany(runtime => runtime.CameraTracks)
                .DistinctBy(option => (option.TrackMove.FileRef, option.TrackMove.UIndex)).ToArray(),
            GestureTracks = gestureTracks,
            ActorTrackAssignments = actorTracks,
            ActorGestureAssignments = actorGestures,
            DirectionTracks = interpRuntimes.SelectMany(runtime => runtime.DirectionTracks).ToArray(),
            FaceOnlyVoEvents = fovoEvents,
            DialogueAudio = interpRuntimes.Select(runtime => runtime.DialogueAudio).FirstOrDefault(audio => audio is not null),
            MainFaceFx = interpRuntimes.Select(runtime => runtime.MainFaceFx).FirstOrDefault(faceFx => faceFx is not null),
            FaceOnlyVoFaceFx = fovoFaceFx,
        };
    }

    private DialogueFaceFxBinding CreateDialogueFaceFxBinding(DialogueNodeExtended node,
        PreviewActorConfiguration actor, float timelineOffset)
    {
        if (node is null || actor is null)
        {
            return null;
        }
        foreach (DialoguePreviewAudioGender gender in GetDialogueLineGenderCandidates())
        {
            ExportEntry dialogueFaceFxExport = ResolveDialogueFaceFxAnimSet(node, gender);
            if (dialogueFaceFxExport is null)
            {
                continue;
            }
            bool isFemale = gender == DialoguePreviewAudioGender.Female;
            if (dialogueFaceFxExport.ClassName == "FaceFXAsset")
            {
                FaceFXAsset dialogueAsset = dialogueFaceFxExport.GetBinaryData<FaceFXAsset>();
                FaceFXLine dialogueLine = FindDialogueFaceFxLine(dialogueAsset.Lines, node, isFemale,
                    dialogueFaceFxExport.Game);
                if (dialogueLine is not null)
                {
                    return new DialogueFaceFxBinding(actor, dialogueAsset, null, dialogueLine, timelineOffset);
                }
                continue;
            }
            if (dialogueFaceFxExport.ClassName != "FaceFXAnimSet")
            {
                continue;
            }

            FaceFXAnimSet animSet = dialogueFaceFxExport.GetBinaryData<FaceFXAnimSet>();
            FaceFXLine line = FindDialogueFaceFxLine(animSet.Lines, node, isFemale, dialogueFaceFxExport.Game);
            if (line is null)
            {
                continue;
            }
            // The DLG owns the authored animation curves, but the actor owns the compiled facial
            // graph and its bone mapping. Combining the DLG AnimSet with a FaceFXAsset found next
            // to it can bind successfully while producing no deformation on this actor's skeleton.
            ExportEntry assetExport = GetDialoguePreviewFaceFxAssetExport(actor);
            if (assetExport is not null)
            {
                return new DialogueFaceFxBinding(actor, assetExport.GetBinaryData<FaceFXAsset>(), animSet, line,
                    timelineOffset);
            }
        }

        // A tagged pawn can carry its own FaceFXAsset and lines. Those are intentionally considered
        // only after every DLG-owned FaceFX reference failed to supply this line.
        ExportEntry importedAssetExport = ResolveExportReference(actor.Construction?.FaceFxAsset, required: false);
        if (importedAssetExport?.ClassName == "FaceFXAsset")
        {
            FaceFXAsset importedAsset = importedAssetExport.GetBinaryData<FaceFXAsset>();
            foreach (DialoguePreviewAudioGender gender in GetDialogueLineGenderCandidates())
            {
                FaceFXLine line = FindDialogueFaceFxLine(importedAsset.Lines, node,
                    gender == DialoguePreviewAudioGender.Female, importedAssetExport.Game);
                if (line is not null)
                {
                    return new DialogueFaceFxBinding(actor, importedAsset, null, line, timelineOffset);
                }
            }
        }
        return null;
    }

    private void BuildDialogueRuntimeActorSnapshots(
        IEnumerable<DialogueTimelineSegment> requestedSegments = null)
    {
        IReadOnlyList<DialogueTimelineSegment> segments = (requestedSegments ?? dialogueTimelineSegments)
            .Where(dialogueRuntimeCache.ContainsKey)
            .Distinct()
            .OrderBy(segment => segment.TreeDepth)
            .ToArray();
        foreach (DialogueTimelineSegment segment in segments)
        {
            DialogueSegmentRuntime runtime = dialogueRuntimeCache[segment];
            runtime.StartActorGestureStates.Clear();
            runtime.EndActorGestureStates.Clear();
            runtime.ActorRootMotionYawOffsets.Clear();
            runtime.ActorRootMotionFacingYawOffsets.Clear();
            runtime.AlignedPlayerRootMotionActors.Clear();
            IReadOnlyDictionary<string, CameraOrigin> inheritedOrigins = segment.Parent is not null
                && dialogueRuntimeCache.TryGetValue(segment.Parent, out DialogueSegmentRuntime parentRuntime)
                ? parentRuntime.EndActorOrigins
                : dialogueNodePreview.Actors.ToDictionary(actor => actor.ActorTag, actor => actor.Origin,
                    StringComparer.OrdinalIgnoreCase);
            foreach (PreviewActorConfiguration actor in previewActors)
            {
                runtime.StartActorOrigins[actor.ActorTag] = inheritedOrigins.GetValueOrDefault(actor.ActorTag,
                    actor.Origin);
            }

            IReadOnlyDictionary<string, Matrix4x4[]> inheritedGesturePoses = segment.Parent is not null
                && dialogueRuntimeCache.TryGetValue(segment.Parent, out parentRuntime)
                    ? parentRuntime.EndActorGesturePoses
                    : new Dictionary<string, Matrix4x4[]>(StringComparer.OrdinalIgnoreCase);
            foreach ((string actorTag, Matrix4x4[] pose) in inheritedGesturePoses)
            {
                runtime.StartActorGesturePoses[actorTag] = (Matrix4x4[])pose.Clone();
            }

            IReadOnlyDictionary<string, DialogueGesturePoseState> inheritedGestureStates = segment.Parent is not null
                && dialogueRuntimeCache.TryGetValue(segment.Parent, out parentRuntime)
                    ? parentRuntime.EndActorGestureStates
                    : new Dictionary<string, DialogueGesturePoseState>(StringComparer.OrdinalIgnoreCase);
            foreach ((string actorTag, DialogueGesturePoseState state) in inheritedGestureStates)
            {
                runtime.StartActorGestureStates[actorTag] = state;
            }

            var resolved = new Dictionary<PreviewActorConfiguration, CameraOrigin>();
            var evaluatedGesturePoses = new Dictionary<string, Matrix4x4[]>(StringComparer.OrdinalIgnoreCase);
            var evaluatedGestureStates = new Dictionary<string, DialogueGesturePoseState>(StringComparer.OrdinalIgnoreCase);
            foreach (PreviewActorConfiguration actor in previewActors)
            {
                CameraOrigin start = runtime.StartActorOrigins[actor.ActorTag];
                TrackMovePlaybackOption trackMove = runtime.ActorTrackAssignments.GetValueOrDefault(actor.ActorTag);
                float? movementTrackEndTime = null;
                int movementKeyCount = 0;
                if (trackMove?.Model?.Keyframes is { Count: > 0 } keys)
                {
                    movementKeyCount = keys.Count;
                    float time = Math.Clamp(segment.Duration, keys[0].Time, keys[^1].Time);
                    movementTrackEndTime = keys[^1].Time;
                    var state = new PreviewActorPlaybackState
                    {
                        Actor = actor,
                        TrackMove = trackMove,
                        OriginalOrigin = start,
                        MoveFrame = GetTrackMoveFrame(trackMove),
                    };
                    resolved[actor] = ResolveActorTrackOrigin(state, EvaluateTrackMove(trackMove, time));
                }
                else
                {
                    resolved[actor] = start;
                }

                if (runtime.ActorGestureAssignments.TryGetValue(actor.ActorTag, out GestureTrackOption gesture)
                    && previewActorAnimationStates.TryGetValue(actor, out PreviewActorAnimationState animationState))
                {
                    bool stageAttachedOneKeyPlayerLocomotion = IsStageAttachedOneKeyPlayerLocomotion(actor,
                        trackMove, start, resolved[actor]);
                    bool inheritedAlignedPlayerLocomotion = TryResolveInheritedPlayerRootMotionAlignment(
                        actor.ActorTag, gesture, GetStructuralDialoguePredecessorRuntimes(segment),
                        out float inheritedRootMotionYawOffset,
                        out float inheritedRootMotionFacingYawOffset);
                    bool alignedPlayerLocomotion = stageAttachedOneKeyPlayerLocomotion
                                                   || inheritedAlignedPlayerLocomotion;
                    if (alignedPlayerLocomotion)
                    {
                        runtime.AlignedPlayerRootMotionActors.Add(actor.ActorTag);
                    }
                    float? startingPoseTimeOverride = ResolveStartingPoseContinuationTime(gesture,
                        runtime.StartActorGestureStates.GetValueOrDefault(actor.ActorTag));
                    animationState.SetTimeline(gesture.StartingPose, gesture.Timeline,
                        previewActorGesturePackageCache, segment.Duration, gesture,
                        maskDialogueOverlayStaticBones: true,
                        // Only a genuine movement spline may transfer gesture motion into the
                        // actor transform inherited by the following dialogue node.
                        extractRootTranslation: ShouldExtractDialogueGestureRootTranslation(
                            isDialogueConversationPreview, movementKeyCount,
                            oneKeyTrackOwnsLocomotion: movementKeyCount == 1 && alignedPlayerLocomotion),
                        startingPoseTimeOverride: startingPoseTimeOverride,
                        animResolver: GetCachedDecompressedAnimSequence);
                    Vector3 rootMotion = movementTrackEndTime is float trackEndTime
                        ? animationState.EvaluateExtractedRootMotionDelta(trackEndTime, segment.Duration)
                        : animationState.EvaluateExtractedRootMotion(segment.Duration);
                    if (rootMotion != Vector3.Zero || alignedPlayerLocomotion)
                    {
                        float rootMotionYawOffset = inheritedAlignedPlayerLocomotion
                            ? inheritedRootMotionYawOffset
                            : ResolveStageAttachedRootMotionYawOffset(resolved[actor], rootMotion,
                                stageAttachedOneKeyPlayerLocomotion);
                        float rootMotionFacingYawOffset = inheritedAlignedPlayerLocomotion
                            ? inheritedRootMotionFacingYawOffset
                            : ResolveStageAttachedRootMotionFacingYawOffset(rootMotion,
                                stageAttachedOneKeyPlayerLocomotion);
                        runtime.ActorRootMotionYawOffsets[actor.ActorTag] = rootMotionYawOffset;
                        runtime.ActorRootMotionFacingYawOffsets[actor.ActorTag] = rootMotionFacingYawOffset;
                        resolved[actor] = ApplyDialogueGestureRootMotion(resolved[actor],
                            RotateDialogueGestureRootMotion(rootMotion, rootMotionYawOffset));
                        resolved[actor] = ApplyDialogueGestureRootMotionFacing(resolved[actor],
                            rootMotionFacingYawOffset);
                    }
                    if (animationState.CaptureGesturePose() is { } pose)
                    {
                        evaluatedGesturePoses[actor.ActorTag] = pose;
                    }
                    if (ResolveDialogueGestureEndState(gesture, segment.Duration, startingPoseTimeOverride)
                        is { } endGestureState)
                    {
                        evaluatedGestureStates[actor.ActorTag] = endGestureState;
                    }
                }
            }
            foreach (PreviewActorConfiguration actor in previewActors)
            {
                bool hasMovementTrack = runtime.ActorTrackAssignments.GetValueOrDefault(actor.ActorTag)?.TrackMove
                    is not null;
                CameraOrigin end = ApplyActorDirectionTracks(runtime.DirectionTracks, actor, segment.Duration,
                    resolved[actor], resolved, hasMovementTrack,
                    previewActorAnimationStates.GetValueOrDefault(actor));
                if (evaluatedGesturePoses.TryGetValue(actor.ActorTag, out Matrix4x4[] pose))
                {
                    runtime.EndActorGesturePoses[actor.ActorTag] = pose;
                }
                else if (runtime.StartActorGesturePoses.TryGetValue(actor.ActorTag, out Matrix4x4[] heldPose))
                {
                    runtime.EndActorGesturePoses[actor.ActorTag] = (Matrix4x4[])heldPose.Clone();
                }
                if (evaluatedGestureStates.TryGetValue(actor.ActorTag, out DialogueGesturePoseState gestureState))
                {
                    runtime.EndActorGestureStates[actor.ActorTag] = gestureState;
                }
                else if (runtime.StartActorGestureStates.TryGetValue(actor.ActorTag,
                             out DialogueGesturePoseState inheritedGestureState))
                {
                    runtime.EndActorGestureStates[actor.ActorTag] = inheritedGestureState;
                }
                runtime.EndActorOrigins[actor.ActorTag] = end;
            }
        }

        BuildDialogueRuntimeLookAtSnapshots(segments);
        BuildDialogueRuntimeCameraSnapshots(segments);
        if (requestedSegments is null)
        {
            ReprojectDialogueActivePathActorOrigins();
        }
    }

    private void BuildDialogueRuntimeLookAtSnapshots(IEnumerable<DialogueTimelineSegment> segments)
    {
        foreach (DialogueTimelineSegment segment in segments)
        {
            DialogueSegmentRuntime runtime = dialogueRuntimeCache[segment];
            DialogueSegmentRuntime parentRuntime = segment.Parent is not null
                                                   && dialogueRuntimeCache.TryGetValue(segment.Parent,
                                                       out DialogueSegmentRuntime resolvedParent)
                ? resolvedParent
                : null;
            PopulateDialogueLookAtState(runtime, parentRuntime?.EndLookAtTargets);
        }
    }

    private void PopulateDialogueLookAtState(DialogueSegmentRuntime runtime,
        IReadOnlyDictionary<string, string> inheritedTargets)
    {
        runtime.StartLookAtTargets.Clear();
        runtime.EndLookAtTargets.Clear();
        foreach (PreviewActorConfiguration actor in previewActors)
        {
            string inheritedTarget = inheritedTargets?.GetValueOrDefault(actor.ActorTag);
            runtime.StartLookAtTargets[actor.ActorTag] = inheritedTarget;
            runtime.EndLookAtTargets[actor.ActorTag] = ResolveDialogueLookAtTarget(runtime.DirectionTracks,
                actor.ActorTag, runtime.Segment.Duration, inheritedTarget);
        }
    }

    private string ResolveDialogueLookAtTarget(IEnumerable<ActorDirectionTrack> directionTracks, string actorTag,
        float time, string inheritedTarget)
    {
        IReadOnlyList<(float Time, bool Enabled, string Target)> keys = directionTracks
            .Where(track => track.IsLookAt && ActorTagMatches(track.Actor?.ActorTag, actorTag))
            .SelectMany(track => track.Keys)
            .Select(key => (key.Time, key.Enabled, key.TargetActorTag))
            .ToArray();
        return ResolveInheritedLookAtTarget(inheritedTarget, keys, time);
    }

    internal static string ResolveInheritedLookAtTarget(string inheritedTarget,
        IReadOnlyList<(float Time, bool Enabled, string Target)> keys, float time)
    {
        (float Time, bool Enabled, string Target) active = default;
        bool found = false;
        foreach ((float keyTime, bool enabled, string target) in keys)
        {
            if (keyTime <= time && (!found || keyTime >= active.Time))
            {
                active = (keyTime, enabled, target);
                found = true;
            }
        }
        if (!found)
        {
            return inheritedTarget;
        }
        return active.Enabled && !string.IsNullOrWhiteSpace(active.Target)
            ? active.Target
            : null;
    }

    private void BuildDialogueRuntimeCameraSnapshots(IEnumerable<DialogueTimelineSegment> segments)
    {
        // An empty camera group means "leave that camera actor where the previous Matinee left it."
        // Project camera state through the tree just like stunt-actor state so direct seeks and
        // linear playback agree, including intervening reply/no-data nodes.
        foreach (DialogueTimelineSegment segment in segments)
        {
            DialogueSegmentRuntime runtime = dialogueRuntimeCache[segment];
            DialogueSegmentRuntime parentRuntime = segment.Parent is not null
                                                   && dialogueRuntimeCache.TryGetValue(segment.Parent,
                                                       out DialogueSegmentRuntime resolvedParent)
                ? resolvedParent
                : null;
            IReadOnlyDictionary<string, CameraOrigin> inheritedOrigins = parentRuntime?.EndCameraOrigins;
            IReadOnlyDictionary<string, float> inheritedFovs = parentRuntime?.EndCameraFovs;
            PopulateDialogueCameraStartState(runtime, inheritedOrigins, inheritedFovs);
            EvaluateDialogueCameraEndState(runtime);
            ResolveDialogueStubCameraCuts(runtime);
        }
    }

    private void PopulateDialogueCameraStartState(DialogueSegmentRuntime runtime,
        IReadOnlyDictionary<string, CameraOrigin> inheritedOrigins,
        IReadOnlyDictionary<string, float> inheritedFovs)
    {
        runtime.StartCameraOrigins.Clear();
        runtime.StartCameraFovs.Clear();
        if (inheritedOrigins is not null)
        {
            foreach ((string actorTag, CameraOrigin origin) in inheritedOrigins)
            {
                runtime.StartCameraOrigins[actorTag] = origin;
                runtime.StartCameraFovs[actorTag] = inheritedFovs?.GetValueOrDefault(actorTag)
                                                    ?? dialoguePreviewInitialCameraFovDegrees;
            }
        }
        foreach (string actorTag in GetDialogueCameraActorTags(runtime))
        {
            if (runtime.StartCameraOrigins.ContainsKey(actorTag))
            {
                continue;
            }
            PlacedCameraState placed = dialoguePlacedCameras.GetValueOrDefault(actorTag);
            PlacedCameraState authored = dialogueAuthoredCameraDefaults.GetValueOrDefault(actorTag);
            DirectorCameraCut cachedCut = runtime.DirectorTracks.SelectMany(option => option.Cuts)
                .FirstOrDefault(cut => string.Equals(cut.CameraActorTag, actorTag,
                    StringComparison.OrdinalIgnoreCase) && cut.FallbackOrigin.HasValue);
            runtime.StartCameraOrigins[actorTag] = ResolveDialogueCameraSeed(placed?.Origin, authored?.Origin,
                cachedCut?.FallbackOrigin, dialoguePreviewInitialCameraOrigin);
            runtime.StartCameraFovs[actorTag] = ResolveDialogueCameraFovSeed(placed?.FovDegrees,
                authored?.FovDegrees, cachedCut?.FallbackFovDegrees, dialoguePreviewInitialCameraFovDegrees);
        }
    }

    private static IEnumerable<string> GetDialogueCameraActorTags(DialogueSegmentRuntime runtime) =>
        runtime.CameraTracks.Select(option => GetCameraActorTag(option.Group))
            .Concat(runtime.DirectorTracks.SelectMany(option => option.Cuts)
                .Select(cut => cut.CameraActorTag))
            .Where(tag => !string.IsNullOrWhiteSpace(tag)
                          && !tag.Equals("None", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase);

    private void EvaluateDialogueCameraEndState(DialogueSegmentRuntime runtime)
    {
        runtime.EndCameraOrigins.Clear();
        runtime.EndCameraFovs.Clear();
        foreach ((string actorTag, CameraOrigin origin) in runtime.StartCameraOrigins)
        {
            runtime.EndCameraOrigins[actorTag] = origin;
            runtime.EndCameraFovs[actorTag] = runtime.StartCameraFovs.GetValueOrDefault(actorTag,
                dialoguePreviewInitialCameraFovDegrees);
        }
        foreach (TrackMovePlaybackOption camera in runtime.CameraTracks)
        {
            string actorTag = GetCameraActorTag(camera.Group);
            if (string.IsNullOrWhiteSpace(actorTag) || camera.Model?.Keyframes is not { Count: > 0 })
            {
                continue;
            }
            CameraOrigin initialOrigin = runtime.StartCameraOrigins.GetValueOrDefault(actorTag,
                dialoguePreviewInitialCameraOrigin);
            float initialFov = runtime.StartCameraFovs.GetValueOrDefault(actorTag,
                dialoguePreviewInitialCameraFovDegrees);
            runtime.EndCameraOrigins[actorTag] = ResolveCameraTrackOrigin(camera,
                EvaluateTrackMove(camera, runtime.Segment.Duration), initialOrigin);
            runtime.EndCameraFovs[actorTag] = camera.FovTrack?.Eval(runtime.Segment.Duration, initialFov)
                                              ?? initialFov;
        }
    }

    private void ResolveDialogueStubCameraCuts(DialogueSegmentRuntime runtime)
    {
        foreach (DirectorCameraCut cut in runtime.DirectorTracks.SelectMany(option => option.Cuts)
                     .Where(cut => cut.Camera is null && cut.SwitchCameraTrack is null
                                                   && !string.IsNullOrWhiteSpace(cut.CameraActorTag)))
        {
            CameraOrigin origin = runtime.StartCameraOrigins.GetValueOrDefault(cut.CameraActorTag,
                cut.FallbackOrigin ?? dialoguePreviewInitialCameraOrigin);
            float fovDegrees = runtime.StartCameraFovs.GetValueOrDefault(cut.CameraActorTag,
                cut.FallbackFovDegrees ?? dialoguePreviewInitialCameraFovDegrees);
            TrackMovePlaybackOption actorCamera = runtime.CameraTracks.FirstOrDefault(option =>
                string.Equals(GetCameraActorTag(option.Group), cut.CameraActorTag,
                    StringComparison.OrdinalIgnoreCase)
                && option.Model?.Keyframes is { Count: > 0 });
            if (actorCamera is not null)
            {
                origin = ResolveCameraTrackOrigin(actorCamera, EvaluateTrackMove(actorCamera, cut.Time), origin);
                fovDegrees = actorCamera.FovTrack?.Eval(cut.Time, fovDegrees) ?? fovDegrees;
            }
            cut.FallbackOrigin = origin;
            cut.FallbackFovDegrees = fovDegrees;
        }
    }

    private void ReprojectDialogueActivePathActorOrigins()
    {
        if (dialogueNodePreview is null || dialogueTimelineActivePath.Count == 0
            || dialogueTimelineActivePath.Any(segment => !dialogueRuntimeCache.ContainsKey(segment)))
        {
            return;
        }

        IReadOnlyDictionary<string, CameraOrigin> inheritedOrigins = dialogueNodePreview.Actors
            .ToDictionary(actor => actor.ActorTag, actor => actor.Origin, StringComparer.OrdinalIgnoreCase);
        var precedingActiveRuntimes = new List<DialogueSegmentRuntime>();
        foreach (DialogueTimelineSegment segment in dialogueTimelineActivePath)
        {
            DialogueSegmentRuntime runtime = dialogueRuntimeCache[segment];
            runtime.StartActorOrigins.Clear();
            runtime.EndActorOrigins.Clear();
            runtime.ActorRootMotionYawOffsets.Clear();
            runtime.ActorRootMotionFacingYawOffsets.Clear();
            runtime.AlignedPlayerRootMotionActors.Clear();
            foreach (PreviewActorConfiguration actor in previewActors)
            {
                runtime.StartActorOrigins[actor.ActorTag] = inheritedOrigins.GetValueOrDefault(actor.ActorTag,
                    actor.Origin);
            }

            var resolved = new Dictionary<PreviewActorConfiguration, CameraOrigin>();
            foreach (PreviewActorConfiguration actor in previewActors)
            {
                CameraOrigin start = runtime.ActorOriginOverrides.GetValueOrDefault(actor.ActorTag,
                    runtime.StartActorOrigins[actor.ActorTag]);
                TrackMovePlaybackOption trackMove = runtime.ActorTrackAssignments.GetValueOrDefault(actor.ActorTag);
                float? movementTrackEndTime = null;
                int movementKeyCount = 0;
                if (trackMove?.Model?.Keyframes is { Count: > 0 } keys)
                {
                    movementKeyCount = keys.Count;
                    float time = Math.Clamp(segment.Duration, keys[0].Time, keys[^1].Time);
                    movementTrackEndTime = keys[^1].Time;
                    var state = new PreviewActorPlaybackState
                    {
                        Actor = actor,
                        TrackMove = trackMove,
                        OriginalOrigin = start,
                        MoveFrame = GetTrackMoveFrame(trackMove),
                    };
                    resolved[actor] = ResolveActorTrackOrigin(state, EvaluateTrackMove(trackMove, time));
                }
                else
                {
                    resolved[actor] = start;
                }

                if (runtime.ActorGestureAssignments.TryGetValue(actor.ActorTag, out GestureTrackOption gesture)
                    && previewActorAnimationStates.TryGetValue(actor, out PreviewActorAnimationState animationState))
                {
                    bool stageAttachedOneKeyPlayerLocomotion = IsStageAttachedOneKeyPlayerLocomotion(actor,
                        trackMove, start, resolved[actor]);
                    bool inheritedAlignedPlayerLocomotion = TryResolveInheritedPlayerRootMotionAlignment(
                        actor.ActorTag, gesture, precedingActiveRuntimes, out float inheritedRootMotionYawOffset,
                        out float inheritedRootMotionFacingYawOffset);
                    bool alignedPlayerLocomotion = stageAttachedOneKeyPlayerLocomotion
                                                   || inheritedAlignedPlayerLocomotion;
                    if (alignedPlayerLocomotion)
                    {
                        runtime.AlignedPlayerRootMotionActors.Add(actor.ActorTag);
                    }
                    float? startingPoseTimeOverride = ResolveStartingPoseContinuationTime(gesture,
                        runtime.StartActorGestureStates.GetValueOrDefault(actor.ActorTag));
                    animationState.SetTimeline(gesture.StartingPose, gesture.Timeline,
                        previewActorGesturePackageCache, segment.Duration, gesture,
                        maskDialogueOverlayStaticBones: true,
                        extractRootTranslation: ShouldExtractDialogueGestureRootTranslation(
                            isDialogueConversationPreview, movementKeyCount,
                            oneKeyTrackOwnsLocomotion: movementKeyCount == 1 && alignedPlayerLocomotion),
                        startingPoseTimeOverride: startingPoseTimeOverride,
                        animResolver: GetCachedDecompressedAnimSequence);
                    Vector3 rootMotion = movementTrackEndTime is float trackEndTime
                        ? animationState.EvaluateExtractedRootMotionDelta(trackEndTime, segment.Duration)
                        : animationState.EvaluateExtractedRootMotion(segment.Duration);
                    float rootMotionYawOffset = inheritedAlignedPlayerLocomotion
                        ? inheritedRootMotionYawOffset
                        : ResolveStageAttachedRootMotionYawOffset(resolved[actor], rootMotion,
                            stageAttachedOneKeyPlayerLocomotion);
                    float rootMotionFacingYawOffset = inheritedAlignedPlayerLocomotion
                        ? inheritedRootMotionFacingYawOffset
                        : ResolveStageAttachedRootMotionFacingYawOffset(rootMotion,
                            stageAttachedOneKeyPlayerLocomotion);
                    runtime.ActorRootMotionYawOffsets[actor.ActorTag] = rootMotionYawOffset;
                    runtime.ActorRootMotionFacingYawOffsets[actor.ActorTag] = rootMotionFacingYawOffset;
                    resolved[actor] = ApplyDialogueGestureRootMotion(resolved[actor],
                        RotateDialogueGestureRootMotion(rootMotion, rootMotionYawOffset));
                    resolved[actor] = ApplyDialogueGestureRootMotionFacing(resolved[actor],
                        rootMotionFacingYawOffset);
                }
            }
            foreach (PreviewActorConfiguration actor in previewActors)
            {
                bool hasMovementTrack = runtime.ActorTrackAssignments.GetValueOrDefault(actor.ActorTag)?.TrackMove
                    is not null;
                runtime.EndActorOrigins[actor.ActorTag] = ApplyActorDirectionTracks(runtime.DirectionTracks, actor,
                    segment.Duration, resolved[actor], resolved, hasMovementTrack,
                    previewActorAnimationStates.GetValueOrDefault(actor));
            }
            inheritedOrigins = runtime.EndActorOrigins;
            precedingActiveRuntimes.Add(runtime);
        }
        ReprojectDialogueActivePathLookAtStates();
        ReprojectDialogueActivePathCameraStates();
    }

    private void ReprojectDialogueActivePathLookAtStates()
    {
        IReadOnlyDictionary<string, string> inheritedTargets = null;
        foreach (DialogueTimelineSegment segment in dialogueTimelineActivePath)
        {
            DialogueSegmentRuntime runtime = dialogueRuntimeCache[segment];
            PopulateDialogueLookAtState(runtime, inheritedTargets);
            inheritedTargets = runtime.EndLookAtTargets;
        }
    }

    private void ReprojectDialogueActivePathCameraStates()
    {
        IReadOnlyDictionary<string, CameraOrigin> inheritedOrigins = null;
        IReadOnlyDictionary<string, float> inheritedFovs = null;
        foreach (DialogueTimelineSegment segment in dialogueTimelineActivePath)
        {
            DialogueSegmentRuntime runtime = dialogueRuntimeCache[segment];
            PopulateDialogueCameraStartState(runtime, inheritedOrigins, inheritedFovs);
            EvaluateDialogueCameraEndState(runtime);
            ResolveDialogueStubCameraCuts(runtime);
            inheritedOrigins = runtime.EndCameraOrigins;
            inheritedFovs = runtime.EndCameraFovs;
        }
    }

    private void ConfigureDialoguePreviewPlayback(bool configureTrackPlayback = true,
        ExportEntry interpDataOverride = null)
    {
        DialoguePreviewSoundpanel.StopPlaying();
        FaceOnlyVoSoundpanel.StopPlaying();
        DialoguePreviewSoundpanel.UnloadExport();
        FaceOnlyVoSoundpanel.UnloadExport();
        activeFaceOnlyVoEvent = null;
        dialoguePreviewAudioStarted = false;
        faceOnlyVoAudioStarted = false;
        ClearDialoguePreviewFaceFx();
        LoadDialoguePreviewFaceFxAssets();
        LoadFaceOnlyVoEvents(interpDataOverride);
        foreach (PreviewActorConfiguration actor in previewActors)
        {
            AttachDialoguePreviewFaceFxAsset(actor);
            if (!dialogueNodePreview.Node.IgnoreBodyGesture)
            {
                GestureTrackOption gesture = availableGestureTracks
                    .Select(option => new { Option = option, Score = GetGestureActorMatchScore(option, actor.ActorTag) })
                    .Where(candidate => candidate.Score > 0)
                    .OrderByDescending(candidate => candidate.Score)
                    .Select(candidate => candidate.Option)
                    .FirstOrDefault();
                if (gesture is not null)
                {
                    previewActorGestureAssignments[actor] = gesture;
                    ApplyAssignedGestureToActor(actor);
                }
            }
            else if (previewActorAnimationStates.TryGetValue(actor, out PreviewActorAnimationState animationState))
            {
                previewActorGestureAssignments.Remove(actor);
                animationState.HoldCurrentGesturePose();
            }
            if (IsDialogueNodeSpeaker(actor))
            {
                ApplyDialoguePreviewFaceFx(actor);
            }
        }

        updatingMulticamControls = true;
        selectedDirectorPlayback = configureTrackPlayback
            ? availableDirectorTracks.FirstOrDefault(option => option.DirectorTrack is not null)
              ?? DirectorPlaybackOption.None
            : DirectorPlaybackOption.None;
        playDirectorMulticam = configureTrackPlayback && selectedDirectorPlayback.Cuts.Count > 0;
        selectedExtraTrackMove = TrackMovePlaybackOption.None;
        playExtraTrackMove = false;
        if (configureTrackPlayback && !playDirectorMulticam)
        {
            selectedExtraTrackMove = availableTrackMoves.FirstOrDefault(option =>
                IsCameraTrackGroup(option.Group, option.FovModel is not null))
                ?? TrackMovePlaybackOption.None;
            playExtraTrackMove = selectedExtraTrackMove.TrackMove is not null;
        }
        DirectorTrackComboBox.SelectedItem = selectedDirectorPlayback;
        ExtraTrackMoveComboBox.SelectedItem = selectedExtraTrackMove;
        DirectorMulticamCheckBox.IsChecked = playDirectorMulticam;
        ExtraTrackMoveCheckBox.IsChecked = playExtraTrackMove;
        updatingMulticamControls = false;
        ActorPlaybackTrackZCheckBox.IsChecked = true;
        BuildActorDirectionTracks(interpDataOverride);
        if (configureTrackPlayback)
        {
            RefreshKeyframeTrackMoveTabs();
        }
    }

    private void LoadFaceOnlyVoEvents(ExportEntry interpDataOverride = null)
    {
        faceOnlyVoEvents.Clear();
        ExportEntry interpData = interpDataOverride ?? dialogueNodePreview?.Node.InterpData;
        if (interpData is null)
        {
            return;
        }

        foreach (ExportEntry group in GetSelectedInterpGroups(interpData))
        {
            foreach (ExportEntry track in GetReferencedExports(group, "InterpTracks")
                         .Where(candidate => candidate.IsA("SFXInterpTrackPlayFaceOnlyVO")))
            {
                ArrayProperty<StructProperty> trackKeys = track.GetProperty<ArrayProperty<StructProperty>>("m_aTrackKeys");
                ArrayProperty<StructProperty> voKeys = track.GetProperty<ArrayProperty<StructProperty>>("m_aFOVOKeys");
                int keyCount = Math.Min(trackKeys?.Count ?? 0, voKeys?.Count ?? 0);
                PreviewActorConfiguration trackActor = ResolveFaceOnlyVoActor(track, group);
                for (int index = 0; index < keyCount; index++)
                {
                    float startTime = trackKeys[index].GetProp<FloatProperty>("fTime")?.Value ?? 0;
                    int conversationIndex = voKeys[index].GetProp<ObjectProperty>("pConversation")?.Value ?? 0;
                    int lineStrRef = voKeys[index].GetProp<IntProperty>("nLineStrRef")?.Value ?? 0;
                    DialogueNodeExtended node = ResolveFaceOnlyVoNode(track.FileRef.GetEntry(conversationIndex), lineStrRef);
                    if (node is not null)
                    {
                        PreviewActorConfiguration actor = trackActor ?? FindPreviewActorByTag(node.SpeakerTag?.SpeakerName);
                        faceOnlyVoEvents.Add(new FaceOnlyVoEvent(startTime, track, group, node, actor));
                    }
                }
            }
        }

        faceOnlyVoEvents.Sort((left, right) => left.StartTime.CompareTo(right.StartTime));
    }

    private PreviewActorConfiguration ResolveFaceOnlyVoActor(ExportEntry track, ExportEntry group)
    {
        string trackActor = track.GetProperty<NameProperty>("m_nmSFXFindActor")?.Value.Instanced;
        string groupActor = group.GetProperty<NameProperty>("m_nmSFXFindActor")?.Value.Instanced;
        string actorTag = string.IsNullOrWhiteSpace(trackActor)
                          || string.Equals(trackActor, "None", StringComparison.OrdinalIgnoreCase)
            ? groupActor
            : trackActor;
        if (string.Equals(actorTag, "Owner", StringComparison.OrdinalIgnoreCase))
        {
            string resolvedOwner = ConversationExtended.ResolveOwnerTagFromExport(track)
                                   ?? ConversationExtended.ResolveOwnerTagFromExport(group);
            if (!string.IsNullOrWhiteSpace(resolvedOwner))
            {
                actorTag = resolvedOwner;
            }
        }
        if (string.IsNullOrWhiteSpace(actorTag)
            || string.Equals(actorTag, "None", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return FindPreviewActorByTag(actorTag);
    }

    private PreviewActorConfiguration FindPreviewActorByTag(string actorTag)
    {
        if (string.IsNullOrWhiteSpace(actorTag))
        {
            return null;
        }

        PreviewActorConfiguration actor = previewActors.FirstOrDefault(candidate =>
            ActorTagMatches(actorTag, candidate.ActorTag));
        if (actor is not null)
        {
            return actor;
        }

        const string faceOnlyVoPrefix = "fovo_";
        string unprefixedActorTag = actorTag.StartsWith(faceOnlyVoPrefix, StringComparison.OrdinalIgnoreCase)
            ? actorTag[faceOnlyVoPrefix.Length..]
            : actorTag;
        return previewActors.FirstOrDefault(candidate =>
        {
            string candidateTag = candidate.ActorTag;
            if (candidateTag.StartsWith(faceOnlyVoPrefix, StringComparison.OrdinalIgnoreCase))
            {
                candidateTag = candidateTag[faceOnlyVoPrefix.Length..];
            }
            return ActorTagMatches(unprefixedActorTag, candidateTag);
        });
    }

    private DialogueNodeExtended ResolveFaceOnlyVoNode(IEntry conversationEntry, int lineStrRef)
    {
        ExportEntry conversationExport = conversationEntry switch
        {
            ExportEntry export => export,
            ImportEntry import => EntryImporter.ResolveImport(import, previewActorGesturePackageCache),
            _ => null
        };
        if (conversationExport is null || lineStrRef == 0)
        {
            return null;
        }

        var conversation = new ConversationExtended(conversationExport);
        conversation.LoadConversation(detailedParse: true);
        return conversation.EntryList.Concat(conversation.ReplyList)
            .FirstOrDefault(node => node.LineStrRef == lineStrRef);
    }

    private void ApplyFaceOnlyVoAtTime(float time, bool playAudio = true)
    {
        FaceOnlyVoEvent faceOnlyVo = faceOnlyVoEvents.LastOrDefault(candidate => candidate.StartTime <= time);
        if (faceOnlyVo is null || time >= GetFaceOnlyVoEndTime(faceOnlyVo))
        {
            if (activeFaceOnlyVoEvent is not null)
            {
                FaceOnlyVoSoundpanel.StopPlaying();
                EndActiveFaceOnlyVo();
            }
            return;
        }

        if (!ReferenceEquals(activeFaceOnlyVoEvent, faceOnlyVo))
        {
            if (activeFaceOnlyVoEvent is not null)
            {
                FaceOnlyVoSoundpanel.StopPlaying();
                EndActiveFaceOnlyVo();
            }
            activeFaceOnlyVoEvent = faceOnlyVo;
            faceOnlyVoAudioStarted = false;
            ApplyFaceOnlyVoFaceFx(faceOnlyVo);
        }

        if (playAudio && !faceOnlyVoAudioStarted)
        {
            ExportEntry audio = GetDialogueNodeAudio(faceOnlyVo.Node);
            if (audio is null && activeDialogueSegmentRuntime is not null
                && faceOnlyVo.Node.LineStrRef == activeDialogueSegmentRuntime.Segment.Node.LineStrRef)
            {
                audio = activeDialogueSegmentRuntime.DialogueAudio;
            }
            if (audio is not null)
            {
                FaceOnlyVoSoundpanel.LoadExport(audio);
                FaceOnlyVoSoundpanel.StopPlaying();
                faceOnlyVoAudioStarted = FaceOnlyVoSoundpanel.StartOrPausePlaying(
                    Math.Max(0, time - faceOnlyVo.StartTime));
            }
        }
    }

    private void ApplyFaceOnlyVoFaceFx(FaceOnlyVoEvent faceOnlyVo)
    {
        if (faceOnlyVo.Actor is null
            || !previewActorAnimationStates.TryGetValue(faceOnlyVo.Actor, out PreviewActorAnimationState animationState))
        {
            return;
        }

        if (activeDialogueSegmentRuntime?.FaceOnlyVoFaceFx.GetValueOrDefault(faceOnlyVo) is { } cachedFaceFx)
        {
            if (cachedFaceFx.AnimSet is not null)
            {
                dialoguePreviewFaceFxAnimSets[cachedFaceFx.Actor] = cachedFaceFx.AnimSet;
            }
            animationState.SetFaceFx(cachedFaceFx.Asset, cachedFaceFx.AnimSet, cachedFaceFx.Line,
                cachedFaceFx.TimelineOffset);
            animationState.SetTime(playbackCurrentTime);
            UpdatePreviewActorSkinning(cachedFaceFx.Actor);
            return;
        }
        DialogueFaceFxBinding binding = CreateDialogueFaceFxBinding(faceOnlyVo.Node, faceOnlyVo.Actor,
            faceOnlyVo.StartTime);
        if (binding is null)
        {
            return;
        }
        if (binding.AnimSet is not null)
        {
            dialoguePreviewFaceFxAnimSets[faceOnlyVo.Actor] = binding.AnimSet;
        }
        animationState.SetFaceFx(binding.Asset, binding.AnimSet, binding.Line, binding.TimelineOffset);
        animationState.SetTime(playbackCurrentTime);
        UpdatePreviewActorSkinning(faceOnlyVo.Actor);
    }

    private static FaceFXLine FindDialogueFaceFxLine(IEnumerable<FaceFXLine> lines, DialogueNodeExtended node,
        bool isFemale, MEGame game)
    {
        if (lines is null)
        {
            return null;
        }
        var candidateNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string parsedLineName = isFemale ? node.FaceFX_Female : node.FaceFX_Male;
        if (!string.IsNullOrWhiteSpace(parsedLineName)
            && !string.Equals(parsedLineName, "None", StringComparison.OrdinalIgnoreCase))
        {
            candidateNames.Add(parsedLineName);
        }

        string baseLineName = $"FXA_{node.LineStrRef}";
        candidateNames.Add($"{baseLineName}_{(isFemale ? 'F' : 'M')}");
        if (isFemale && game.IsGame1())
        {
            candidateNames.Add(baseLineName);
        }

        FaceFXLine line = lines.FirstOrDefault(candidate =>
            candidateNames.Contains(candidate.NameAsString));
        if (line is not null)
        {
            return line;
        }

        string lineId = node.LineStrRef.ToString(CultureInfo.InvariantCulture);
        return lines.FirstOrDefault(candidate =>
            string.Equals(candidate.ID, lineId, StringComparison.OrdinalIgnoreCase));
    }

    private void EndActiveFaceOnlyVo()
    {
        PreviewActorConfiguration actor = activeFaceOnlyVoEvent?.Actor;
        activeFaceOnlyVoEvent = null;
        faceOnlyVoAudioStarted = false;
        if (actor is null || !previewActorAnimationStates.TryGetValue(actor, out PreviewActorAnimationState animationState))
        {
            return;
        }

        dialoguePreviewFaceFxAnimSets.Remove(actor);
        animationState.ClearFaceFx();
        AttachDialoguePreviewFaceFxAsset(actor);
        if (IsDialogueNodeSpeaker(actor))
        {
            ApplyDialoguePreviewFaceFx(actor);
        }
        animationState.SetTime(playbackCurrentTime);
        UpdatePreviewActorSkinning(actor);
    }

    private IEnumerable<DialoguePreviewAudioGender> GetDialogueLineGenderCandidates()
    {
        DialoguePreviewAudioGender preferred = dialogueNodePreview?.PlayerSelection.UseFemaleLines == true
            ? DialoguePreviewAudioGender.Female
            : DialoguePreviewAudioGender.Male;
        yield return preferred;
        yield return preferred == DialoguePreviewAudioGender.Female
            ? DialoguePreviewAudioGender.Male
            : DialoguePreviewAudioGender.Female;
    }

    private ExportEntry GetDialogueNodeAudio(DialogueNodeExtended node)
    {
        if (node is null)
        {
            return null;
        }

        foreach (DialoguePreviewAudioGender gender in GetDialogueLineGenderCandidates())
        {
            ExportEntry audio = gender == DialoguePreviewAudioGender.Female
                ? node.WwiseStream_Female
                : node.WwiseStream_Male;
            if (audio is not null)
            {
                return audio;
            }

            string suffix = gender == DialoguePreviewAudioGender.Female ? "_f" : "_m";
            string token = $"{node.LineStrRef}{suffix}";
            IEnumerable<IMEPackage> packages = new[]
                {
                    node.InterpData?.FileRef,
                    dialogueNodePreview?.Conversation?.Export?.FileRef,
                }
                .Where(package => package is not null)
                .Distinct();
            ExportEntry fallback = packages.SelectMany(package => package.Exports)
                .FirstOrDefault(export => export.ClassName == "WwiseStream"
                                          && export.ObjectNameString.Contains(token,
                                              StringComparison.OrdinalIgnoreCase));
            if (fallback is not null)
            {
                return fallback;
            }
        }
        return null;
    }

    private ExportEntry ResolveDialogueFaceFxAnimSet(DialogueNodeExtended node, DialoguePreviewAudioGender gender)
    {
        IEntry animSetEntry = gender == DialoguePreviewAudioGender.Female
            ? node?.SpeakerTag?.FaceFX_Female
            : node?.SpeakerTag?.FaceFX_Male;
        return animSetEntry switch
        {
            ExportEntry export => export,
            ImportEntry import => EntryImporter.ResolveImport(import, previewActorGesturePackageCache),
            _ => null
        };
    }

    private float GetFaceOnlyVoEndTime(FaceOnlyVoEvent faceOnlyVo)
    {
        FaceOnlyVoEvent nextEvent = faceOnlyVoEvents.FirstOrDefault(candidate => candidate.StartTime > faceOnlyVo.StartTime);
        float timelineEndTime = isPlayingDialogueTimeline || isDialogueConversationPreview
            ? activeDialogueTimelineSegment?.Duration
              ?? dialogueNodePreview?.Node.InterpData?.GetProperty<FloatProperty>("InterpLength")?.Value
              ?? 0
            : playbackEndTime;
        return nextEvent?.StartTime ?? MathF.Max(timelineEndTime, faceOnlyVo.StartTime + 0.001f);
    }

    private void LoadDialoguePreviewFaceFxAssets()
    {
        string packagePath = FindDialoguePreviewFaceFxPackagePath(CurrentLoadedExport.Game);
        if (dialoguePreviewFaceFxPackage is not null
            && string.Equals(dialoguePreviewFaceFxPackage.FilePath, packagePath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        dialoguePreviewFaceFxPackage?.Dispose();
        dialoguePreviewFaceFxPackage = null;
        if (packagePath is null)
        {
            return;
        }

        dialoguePreviewFaceFxPackage = MEPackageHandler.OpenMEPackage(packagePath);
    }

    private void ApplyDialoguePreviewFaceFx(PreviewActorConfiguration actor)
    {
        if (!IsDialogueNodeSpeaker(actor)
            || !previewActorAnimationStates.TryGetValue(actor, out PreviewActorAnimationState animationState))
        {
            return;
        }

        DialogueFaceFxBinding binding = CreateDialogueFaceFxBinding(dialogueNodePreview.Node, actor,
            dialogueNodePreview.VoStartTime);
        if (binding is null)
        {
            return;
        }
        if (binding.AnimSet is not null)
        {
            dialoguePreviewFaceFxAnimSets[actor] = binding.AnimSet;
        }
        animationState.SetFaceFx(binding.Asset, binding.AnimSet, binding.Line, binding.TimelineOffset);
        UpdatePreviewActorSkinning(actor);
    }

    private void AttachDialoguePreviewFaceFxAsset(PreviewActorConfiguration actor)
    {
        if (!previewActorAnimationStates.TryGetValue(actor, out PreviewActorAnimationState animationState))
        {
            return;
        }

        ExportEntry assetExport = GetDialoguePreviewFaceFxAssetExport(actor);
        if (assetExport is not null)
        {
            actor.Construction ??= new DialogueActorConstructionCache { ActorTag = actor.ActorTag };
            actor.Construction.FaceFxAsset ??= CreateExportReference(assetExport);
            animationState.AttachFaceFx(assetExport.GetBinaryData<FaceFXAsset>());
        }
    }

    private void ClearDialoguePreviewFaceFx()
    {
        dialoguePreviewFaceFxAnimSets.Clear();
        foreach (KeyValuePair<PreviewActorConfiguration, PreviewActorAnimationState> pair in previewActorAnimationStates)
        {
            pair.Value.ClearFaceFx();
            UpdatePreviewActorSkinning(pair.Key);
        }
    }

    private bool IsDialogueNodeSpeaker(PreviewActorConfiguration actor) =>
        dialogueNodePreview?.Node.SpeakerTag is { } speaker
        && ActorTagMatches(speaker.SpeakerName, actor.ActorTag);

    private void BuildActorDirectionTracks(ExportEntry interpDataOverride = null)
    {
        actorDirectionTracks.Clear();
        ExportEntry interpData = interpDataOverride ?? dialogueNodePreview?.Node.InterpData;
        if (interpData is null)
        {
            return;
        }

        foreach (ExportEntry group in GetSelectedInterpGroups(interpData))
        {
            PreviewActorConfiguration groupActor = previewActors
                .Select(candidate => new { Actor = candidate, Score = GetActorGroupMatchScore(group, candidate.ActorTag) })
                .Where(candidate => candidate.Score > 0)
                .OrderByDescending(candidate => candidate.Score)
                .Select(candidate => candidate.Actor)
                .FirstOrDefault();

            foreach (ExportEntry track in GetReferencedExports(group, "InterpTracks")
                         .Where(track => track.IsA("BioEvtSysTrackSetFacing") || track.IsA("BioEvtSysTrackLookAt")))
            {
                string trackActorTag = GetDirectionTrackActorTag(track);
                PreviewActorConfiguration actor = trackActorTag is null
                    ? groupActor
                    : FindPreviewActorByTag(trackActorTag);
                if (actor is null)
                {
                    continue;
                }
                bool isLookAt = track.IsA("BioEvtSysTrackLookAt");
                string dataPropertyName = isLookAt ? "m_aLookAtKeys" : "m_aFacingKeys";
                ArrayProperty<StructProperty> times = track.GetProperty<ArrayProperty<StructProperty>>("m_aTrackKeys");
                ArrayProperty<StructProperty> data = track.GetProperty<ArrayProperty<StructProperty>>(dataPropertyName);
                if (times is null || data is null)
                {
                    continue;
                }

                List<ActorDirectionKey> keys = [];
                for (int index = 0; index < Math.Min(times.Count, data.Count); index++)
                {
                    float keyTime = times[index].GetProp<FloatProperty>("fTime")?.Value ?? 0;
                    if (isLookAt)
                    {
                        bool enabled = data[index].GetProp<BoolProperty>("bEnabled")?.Value ?? false;
                        string targetActorTag = enabled ? FindDirectionTargetActor(data[index], actor.ActorTag) : null;
                        keys.Add(new ActorDirectionKey(keyTime, targetActorTag is not null, targetActorTag, null, 0));
                    }
                    else
                    {
                        string stageNode = data[index].GetProp<NameProperty>("nmStageNode")?.Value.Instanced;
                        bool applyOrientation = data[index].GetProp<BoolProperty>("bApplyOrientation")?.Value ?? false;
                        float orientation = applyOrientation
                            ? data[index].GetProp<FloatProperty>("fOrientation")?.Value ?? 0
                            : 0;
                        bool enabled = !string.IsNullOrWhiteSpace(stageNode)
                                       && dialogueNodePreview.StageContext.StageNodeOrigins.ContainsKey(stageNode);
                        keys.Add(new ActorDirectionKey(keyTime, enabled, null, stageNode, orientation));
                    }
                }
                if (keys.Count > 0)
                {
                    actorDirectionTracks.Add(new ActorDirectionTrack(actor, isLookAt,
                        keys.OrderBy(key => key.Time).ToArray()));
                }
            }
        }
    }

    private ExportEntry GetDialoguePreviewFaceFxAssetExport(PreviewActorConfiguration actor)
    {
        // This applies uniformly to every actor: use the FaceFXAsset discovered on the actor/pawn,
        // one of its components, or its archetype chain. The DLG separately supplies the AnimSet
        // and line. Player presets and actors without an imported graph fall back to the matching
        // shared base-game asset.
        ExportEntry importedActorAsset = ResolveExportReference(actor?.Construction?.FaceFxAsset, required: false);
        if (importedActorAsset?.ClassName == "FaceFXAsset")
        {
            return importedActorAsset;
        }
        if (dialoguePreviewFaceFxPackage is not null && !string.IsNullOrWhiteSpace(actor?.FaceFxAssetName))
        {
            ExportEntry baseGameAsset = dialoguePreviewFaceFxPackage.Exports.FirstOrDefault(export =>
                export.ClassName == "FaceFXAsset"
                && export.ObjectNameString.Equals(actor.FaceFxAssetName, StringComparison.OrdinalIgnoreCase));
            if (baseGameAsset is not null)
            {
                return baseGameAsset;
            }
        }
        return null;
    }

    internal static string GetDirectionTrackActorTag(ExportEntry track)
    {
        string actorTag = track?.GetProperty<NameProperty>("m_nmFindActor")?.Value.Instanced
                          ?? track?.GetProperty<StrProperty>("m_nmFindActor")?.Value;
        return string.IsNullOrWhiteSpace(actorTag)
               || actorTag.Equals("None", StringComparison.OrdinalIgnoreCase)
            ? null
            : actorTag;
    }

    private string FindDirectionTargetActor(StructProperty keyData, string sourceActorTag)
    {
        string candidate = keyData.GetProp<NameProperty>("nmFindActor")?.Value.Instanced
                           ?? keyData.GetProp<StrProperty>("nmFindActor")?.Value;
        return !string.IsNullOrWhiteSpace(candidate)
               && !candidate.Equals("None", StringComparison.OrdinalIgnoreCase)
               && !ActorTagMatches(candidate, sourceActorTag)
            ? candidate
            : null;
    }

    private CameraOrigin ApplyActorDirectionTracks(PreviewActorConfiguration actor, float time, CameraOrigin origin,
        IReadOnlyDictionary<PreviewActorConfiguration, CameraOrigin> resolvedActorOrigins, bool hasMovementTrack,
        PreviewActorAnimationState animationState)
        => ApplyActorDirectionTracks(actorDirectionTracks, actor, time, origin, resolvedActorOrigins,
            hasMovementTrack, animationState);

    private CameraOrigin ApplyActorDirectionTracks(IEnumerable<ActorDirectionTrack> directionTracks,
        PreviewActorConfiguration actor, float time, CameraOrigin origin,
        IReadOnlyDictionary<PreviewActorConfiguration, CameraOrigin> resolvedActorOrigins, bool hasMovementTrack,
        PreviewActorAnimationState animationState)
    {
        foreach (ActorDirectionTrack track in directionTracks.Where(track => ReferenceEquals(track.Actor, actor)))
        {
            ActorDirectionKey key = track.Keys.LastOrDefault(candidate => candidate.Time <= time);
            if (key is not { Enabled: true })
            {
                continue;
            }

            if (!track.IsLookAt && key.TargetStageNode is not null
                && dialogueNodePreview.StageContext.StageNodeOrigins.TryGetValue(key.TargetStageNode,
                    out CameraOrigin stageNodeOrigin))
            {
                ActorDirectionKey nextFacingKey = track.Keys.FirstOrDefault(candidate =>
                    candidate.Time > key.Time && candidate is { Enabled: true, TargetStageNode: not null });
                Vector3 rootMotionSinceFacingKey = !hasMovementTrack && nextFacingKey is not null
                    && animationState?.HasTimeline == true
                    ? animationState.EvaluateExtractedRootMotionDelta(key.Time, time)
                    : Vector3.Zero;
                origin = ApplySetFacingStageNode(origin, stageNodeOrigin, hasMovementTrack, key.OrientationOffset,
                    rootMotionSinceFacingKey, nextFacingKey is not null);
                continue;
            }

            if (!DirectionTrackControlsActorTransform(track.IsLookAt))
            {
                // BioEvtSysTrackLookAt drives the character gaze, not the pawn transform.
                // Rotating the whole preview actor here turns a forward root-motion walk sideways.
                continue;
            }

            PreviewActorConfiguration targetActor = key.TargetActorTag is null
                ? null
                : resolvedActorOrigins.Keys.FirstOrDefault(candidate =>
                    ActorTagMatches(key.TargetActorTag, candidate.ActorTag));
            if (targetActor is not null)
            {
                origin = ApplyActorDirectionRotation(origin, resolvedActorOrigins[targetActor].Location,
                    includePitch: true, orientationOffset: key.OrientationOffset);
            }
        }
        return origin;
    }

    internal static bool DirectionTrackControlsActorTransform(bool isLookAt) => !isLookAt;

    internal static Matrix4x4 ApplyLookAtBoneRotation(Matrix4x4 componentTransform, Vector3 targetComponent)
    {
        Vector3 direction = targetComponent - componentTransform.Translation;
        if (direction.LengthSquared() <= float.Epsilon)
        {
            return componentTransform;
        }

        float yaw = Math.Clamp(MathF.Atan2(direction.Y, direction.X) * (180f / MathF.PI), -70f, 70f);
        float horizontalDistance = MathF.Sqrt(direction.X * direction.X + direction.Y * direction.Y);
        float pitch = Math.Clamp(MathF.Atan2(direction.Z, horizontalDistance) * (180f / MathF.PI), -35f, 35f);
        Matrix4x4 lookAtRotation = Rotator.FromDegreesVector(new Vector3(0, pitch, yaw)).ToRotationMatrix();
        Vector3 translation = componentTransform.Translation;
        componentTransform.Translation = Vector3.Zero;
        componentTransform *= lookAtRotation;
        componentTransform.Translation = translation;
        return componentTransform;
    }

    internal static CameraOrigin ApplySetFacingStageNode(CameraOrigin actorOrigin, CameraOrigin stageNodeOrigin,
        bool hasMovementTrack, float orientationOffset, Vector3 rootMotionSinceFacingKey = default,
        bool hasFollowingFacingKey = false)
    {
        Vector3 location = actorOrigin.Location;
        if (!hasMovementTrack)
        {
            // Stage nodes identify the body slot, while every preview actor renders its BodyMesh
            // 88 units below the pawn origin. Compensate for that shared render offset when a
            // SetFacing key supplies the pawn location.
            location = stageNodeOrigin.Location;
            location.Z -= PreviewBodyMeshRelativeZ;
        }
        Vector3 rotation = actorOrigin.Rotation;
        rotation.Z = stageNodeOrigin.Rotation.Z + orientationOffset;
        var facedOrigin = new CameraOrigin(location, rotation);
        return hasMovementTrack || !hasFollowingFacingKey
            ? facedOrigin
            : ApplyDialogueGestureRootMotion(facedOrigin, rootMotionSinceFacingKey);
    }

    internal static CameraOrigin ApplyActorDirectionRotation(CameraOrigin actorOrigin, Vector3 targetLocation,
        bool includePitch, float orientationOffset)
    {
        Vector3 direction = targetLocation - actorOrigin.Location;
        if (direction.LengthSquared() <= float.Epsilon)
        {
            return actorOrigin;
        }

        float yaw = MathF.Atan2(direction.Y, direction.X) * (180f / MathF.PI) + orientationOffset;
        Vector3 rotation = actorOrigin.Rotation;
        if (includePitch)
        {
            float horizontalDistance = MathF.Sqrt(direction.X * direction.X + direction.Y * direction.Y);
            rotation.Y = MathF.Atan2(direction.Z, horizontalDistance) * (180f / MathF.PI);
        }
        rotation.Z = yaw;
        return new CameraOrigin(actorOrigin.Location, rotation);
    }

    private int GetGestureActorMatchScore(GestureTrackOption gesture, string actorTag)
    {
        string findActor = gesture.Track?.GetProperty<NameProperty>("m_nmFindActor")?.Value.Instanced;
        int score = GetActorGroupMatchScore(gesture.Group, actorTag);
        if (ActorTagMatches(findActor, actorTag))
        {
            score += 4;
        }
        return score;
    }

    private void SetPreviewActorStatus(string status)
    {
        PreviewActorStatusTextBlock.Text = status;
    }

    private void ResolveDialoguePreviewActorConstructions()
    {
        foreach (PreviewActorConfiguration actor in previewActors)
        {
            if (actor.BaseGameModelsOnly)
            {
                continue;
            }

            ExportEntry linkedSourceActor = FindLinkedDialoguePreviewActor(actor.ActorTag);
            if (linkedSourceActor is not null)
            {
                IReadOnlyList<TaggedDialoguePreviewActor> linkedFallbackActors =
                    FindTaggedDialoguePreviewActors(actor.ActorTag);
                DialogueActorConstructionCache linkedConstruction = BuildDialogueActorConstruction(
                    actor.ActorTag, linkedSourceActor);
                SupplementDialogueActorHeadAndHair(linkedConstruction, linkedSourceActor, linkedFallbackActors);
                if (linkedConstruction.Meshes.Count > 0)
                {
                    SetDialogueActorConstruction(actor, linkedConstruction);
                    continue;
                }
            }

            bool isHenchman = IsDialoguePreviewHenchmanTag(actor.ActorTag);
            IReadOnlyList<TaggedDialoguePreviewActor> prioritizedHenchmanActors = isHenchman
                ? FindTaggedDialoguePreviewActors(actor.ActorTag)
                : null;
            ExportEntry cachedSourceActor = ResolveExportReference(actor.Construction?.SourceActor, required: false);
            ExportEntry preferredHenchmanActor = prioritizedHenchmanActors?.FirstOrDefault()?.Actor;
            bool shouldReplaceCachedHenchmanActor = preferredHenchmanActor is not null
                                                    && (cachedSourceActor is null
                                                        || GetDialogueHenchmanActorTypePriority(preferredHenchmanActor.ClassName)
                                                        < GetDialogueHenchmanActorTypePriority(cachedSourceActor.ClassName));

            if (actor.Construction?.Meshes.Count > 0
                && !shouldReplaceCachedHenchmanActor
                && actor.Construction.Meshes.All(mesh =>
                    ResolveExportReference(mesh.MeshExport, required: false)?.ClassName == "SkeletalMesh"))
            {
                // Older caches may contain all of the actor meshes but no FaceFX reference because
                // the graph is normally owned by the inherited conversation module rather than a
                // property directly on the pawn. Repair that construction without rebuilding or
                // replacing its cached meshes.
                if (actor.Construction.FaceFxAsset is null
                    && cachedSourceActor is not null)
                {
                    IEnumerable<ExportEntry> cachedRelatedExports = actor.Construction.Meshes
                        .SelectMany(mesh => new[]
                        {
                            ResolveExportReference(mesh.ComponentExport, required: false),
                            ResolveExportReference(mesh.MeshExport, required: false),
                        })
                        .Where(export => export is not null);
                    actor.Construction.FaceFxAsset = CreateExportReference(
                        FindFaceFxAsset(cachedSourceActor, cachedRelatedExports));
                }
                actor.ModelName = GetCachedActorModelName(actor.Construction, PreviewActorModelComponent.Body);
                actor.HeadModelName = GetCachedActorModelName(actor.Construction, PreviewActorModelComponent.Head);
                actor.HairModelName = GetCachedActorModelName(actor.Construction, PreviewActorModelComponent.Hair);
                actor.FaceFxAssetName = actor.Construction.FaceFxAsset?.InstancedFullPath?.Split('.').LastOrDefault();
                continue;
            }

            IReadOnlyList<TaggedDialoguePreviewActor> taggedActors = prioritizedHenchmanActors
                                                                      ?? FindTaggedDialoguePreviewActors(actor.ActorTag);
            ExportEntry sourceActor = shouldReplaceCachedHenchmanActor
                ? preferredHenchmanActor
                : cachedSourceActor ?? taggedActors.FirstOrDefault()?.Actor
                  ?? FindDirectLevelOrSquadmateActor(actor.ActorTag, previewActorGame);
            if (sourceActor is null)
            {
                actor.Construction = null;
                actor.ModelName = null;
                actor.HeadModelName = null;
                actor.HairModelName = null;
                actor.FaceFxAssetName = null;
                continue;
            }

            DialogueActorConstructionCache construction = BuildDialogueActorConstruction(actor.ActorTag, sourceActor);
            SupplementDialogueActorHeadAndHair(construction, sourceActor, taggedActors);
            if (construction.Meshes.Count == 0)
            {
                continue;
            }
            SetDialogueActorConstruction(actor, construction);
        }
    }

    private DialogueSegmentRuntime BuildDialogueSegmentRuntime(DialogueTimelineSegment segment)
    {
        DialogueTimelineSegment previousContext = dialogueSceneShopContextSegment;
        dialogueSceneShopContextSegment = segment;
        try
        {
            dialogueNodePreview = dialogueNodePreview with
            {
                Node = segment.Node,
                VoStartTime = GetDialogueNodeVoStartTime(segment.Node)
            };
            IReadOnlyList<ExportEntry> interpDatas = GetDialogueNodeInterpDatas(segment.Node);
            var interpRuntimes = new List<DialogueSegmentRuntime>();
            foreach (ExportEntry interpData in interpDatas.DefaultIfEmpty())
            {
                ExportEntry trackMove = FindSelectedDialoguePreviewTrackMove(interpData);
                if (trackMove is not null)
                {
                    LoadExport(trackMove);
                }
                else
                {
                    ResetTrackPlaybackOptionsForCachedNode();
                    RefreshMulticamPlaybackOptions(null, interpData);
                    RefreshAvailableGestureTracksForInterpData(interpData);
                }

                bool hasCameraPlayback = availableDirectorTracks.Any(option =>
                    option.DirectorTrack is not null && option.Cuts.Count > 0);
                ConfigureDialoguePreviewPlayback(configureTrackPlayback: trackMove is not null || hasCameraPlayback,
                    interpDataOverride: interpData);
                interpRuntimes.Add(CaptureDialogueSegmentRuntime(segment));
            }
            DialogueSegmentRuntime runtime = MergeDialogueSegmentRuntimes(segment, interpRuntimes);
            RepairMissingActorAssignments(runtime);
            PopulateEnhancedSegmentTracks(runtime, interpDatas);
            return runtime;
        }
        finally
        {
            dialogueSceneShopContextSegment = previousContext;
        }
    }

    private ExportEntry FindLinkedDialoguePreviewActor(string actorTag)
    {
        if (ActiveDialogueActorConfiguration?.StageContext?.ActorBindings is not { } bindings)
        {
            return null;
        }

        IEnumerable<string> aliases = IsDialoguePreviewHenchmanTag(actorTag)
            ? [actorTag]
            : dialoguePreviewActorTagAliases.GetValueOrDefault(actorTag) ?? [actorTag];
        return aliases.Prepend(actorTag)
            .Where(alias => !string.IsNullOrWhiteSpace(alias))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .SelectMany(alias => bindings.GetValueOrDefault(alias) ?? [])
            .DistinctBy(candidate => (candidate.FileRef, candidate.UIndex))
            .Where(candidate => ActorProxy.CanCreate(candidate) && ActorHasPreviewSkeletalMesh(candidate))
            .OrderBy(candidate => IsDialoguePreviewHenchmanTag(actorTag)
                ? GetDialogueHenchmanActorTypePriority(candidate.ClassName)
                : 0)
            .ThenBy(candidate => IsDialoguePreviewHenchmanTag(actorTag)
                ? GetDialogueHenchmanActorClassPriority(candidate.ClassName)
                : 0)
            .FirstOrDefault();
    }

    private static void SetDialogueActorConstruction(PreviewActorConfiguration actor,
        DialogueActorConstructionCache construction)
    {
        actor.Construction = construction;
        actor.ModelName = GetCachedActorModelName(construction, PreviewActorModelComponent.Body);
        actor.HeadModelName = GetCachedActorModelName(construction, PreviewActorModelComponent.Head);
        actor.HairModelName = GetCachedActorModelName(construction, PreviewActorModelComponent.Hair);
        actor.FaceFxAssetName = construction.FaceFxAsset?.InstancedFullPath?.Split('.').LastOrDefault();
    }

    private IReadOnlyList<TaggedDialoguePreviewActor> FindTaggedDialoguePreviewActors(string actorTag)
    {
        if (previewAssetDatabase is null || string.IsNullOrWhiteSpace(actorTag))
        {
            return [];
        }

        IEnumerable<string> searchTags = dialoguePreviewActorTagAliases.GetValueOrDefault(actorTag)
            ?? [actorTag];
        if (IsDialoguePreviewHenchmanTag(actorTag))
        {
            // NodeN and Hench_Big/Hench_Small remain playback aliases, but they are not
            // construction sources. The selected real squadmate tag alone chooses the pawn.
            searchTags = [actorTag];
        }
        IEnumerable<TagUsage> candidateUsages = searchTags
            .Where(tag => !string.IsNullOrWhiteSpace(tag)
                          && !tag.Equals("player", StringComparison.OrdinalIgnoreCase)
                          && !tag.Equals("owner", StringComparison.OrdinalIgnoreCase))
            .Prepend(actorTag)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .SelectMany(tag => previewAssetDatabase.Tags
                .Where(record => record.Tag.Equals(tag, StringComparison.OrdinalIgnoreCase))
                .SelectMany(record => record.Usages))
            .DistinctBy(usage => (usage.FileKey, usage.UIndex));
        IOrderedEnumerable<TagUsage> orderedUsages = IsDialoguePreviewHenchmanTag(actorTag)
            ? candidateUsages.OrderBy(GetDialogueHenchmanActorUsagePriority)
            : candidateUsages.OrderBy(GetDialogueActorUsagePriority);
        TagUsage[] usages = orderedUsages
            .ThenBy(usage => usage.FileKey)
            .ThenBy(usage => usage.UIndex)
            .ToArray();

        var actors = new List<TaggedDialoguePreviewActor>();
        bool foundBaseGameActor = false;
        bool foundBaseGameHead = false;
        bool foundBaseGameHair = false;
        foreach (TagUsage usage in usages)
        {
            if ((usage.IsInMod || usage.IsInDLC) && foundBaseGameActor)
            {
                // Head/hair supplementation is intentionally vanilla-only. Once the base-game
                // candidates are exhausted there is no reason to load DLC or mod packages.
                break;
            }
            if (!previewAssetFilePaths.TryGetValue(usage.FileKey, out string packagePath))
            {
                continue;
            }
            try
            {
                IMEPackage package = previewActorGesturePackageCache.GetCachedPackage(packagePath);
                if (package?.TryGetUExport(usage.UIndex, out ExportEntry candidate) == true
                    && ActorProxy.CanCreate(candidate) && ActorHasPreviewSkeletalMesh(candidate))
                {
                    actors.Add(new TaggedDialoguePreviewActor(candidate, usage));
                    if (!usage.IsInMod && !usage.IsInDLC)
                    {
                        foundBaseGameActor = true;
                        foundBaseGameHead |= ActorHasNamedPreviewSkeletalMesh(candidate,
                            "HeadMesh", "m_oHeadMesh");
                        foundBaseGameHair |= ActorHasNamedPreviewSkeletalMesh(candidate,
                            "HairMesh", "m_oHairMesh");
                        if (foundBaseGameHead && foundBaseGameHair)
                        {
                            break;
                        }
                    }
                    else
                    {
                        // There was no usable base-game actor. Use the first prioritized DLC/mod
                        // source without sourcing missing pieces from another mod.
                        break;
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                              or InvalidDataException)
            {
                // A database may outlive an installed mod. Continue to the next vanilla/DLC candidate.
            }
        }
        return actors;
    }

    private void SupplementDialogueActorHeadAndHair(DialogueActorConstructionCache construction,
        ExportEntry sourceActor, IReadOnlyList<TaggedDialoguePreviewActor> taggedActors)
    {
        bool missingHead = !HasDialogueActorPrimaryComponent(construction, PreviewActorModelComponent.Head,
            "HeadMesh");
        bool missingHair = !HasDialogueActorPrimaryComponent(construction, PreviewActorModelComponent.Hair,
            "HairMesh");
        if (!missingHead && !missingHair)
        {
            return;
        }

        foreach (TaggedDialoguePreviewActor taggedActor in taggedActors
                     .Where(candidate => !candidate.Usage.IsInMod && !candidate.Usage.IsInDLC
                                         && !IsSameExport(candidate.Actor, sourceActor)))
        {
            DialogueActorConstructionCache fallback = BuildDialogueActorConstruction(
                construction.ActorTag, taggedActor.Actor);
            if (missingHead && FindDialogueActorPrimaryComponent(fallback,
                    PreviewActorModelComponent.Head, "HeadMesh") is { } head)
            {
                construction.Meshes.Add(head);
                missingHead = false;
            }
            if (missingHair && FindDialogueActorPrimaryComponent(fallback,
                    PreviewActorModelComponent.Hair, "HairMesh") is { } hair)
            {
                construction.Meshes.Add(hair);
                missingHair = false;
            }
            construction.FaceFxAsset ??= fallback.FaceFxAsset;
            if (!missingHead && !missingHair)
            {
                break;
            }
        }
    }

    private static bool HasDialogueActorPrimaryComponent(DialogueActorConstructionCache construction,
        PreviewActorModelComponent component, string slotName) =>
        FindDialogueActorPrimaryComponent(construction, component, slotName) is not null;

    private static DialogueActorMeshCache FindDialogueActorPrimaryComponent(
        DialogueActorConstructionCache construction, PreviewActorModelComponent component, string slotName) =>
        construction?.Meshes?.FirstOrDefault(mesh => mesh.Component == component
                                                    && string.Equals(mesh.SlotName, slotName,
                                                        StringComparison.OrdinalIgnoreCase));

    private bool ActorHasPreviewSkeletalMesh(ExportEntry actor)
    {
        IEnumerable<ExportEntry> components = new[]
            {
                FindInheritedObjectExport(actor, "BodyMesh", "SkeletalMeshComponent", "Mesh"),
                FindInheritedObjectExport(actor, "HeadMesh", "m_oHeadMesh"),
                FindInheritedObjectExport(actor, "HairMesh", "m_oHairMesh"),
            }
            .Concat(EnumerateInheritedObjectExports(actor)
                .Where(pair => pair.Export?.IsA("SkeletalMeshComponent") == true)
                .Select(pair => pair.Export))
            .Where(component => component is not null)
            .DistinctBy(component => (component.FileRef, component.UIndex));
        return components.Any(component => component.ClassName == "SkeletalMesh"
                                           || FindInheritedObjectExport(component, "SkeletalMesh")?.ClassName
                                           == "SkeletalMesh");
    }

    private bool ActorHasNamedPreviewSkeletalMesh(ExportEntry actor, params string[] propertyNames)
    {
        ExportEntry component = FindInheritedObjectExport(actor, propertyNames);
        return component?.ClassName == "SkeletalMesh"
               || FindInheritedObjectExport(component, "SkeletalMesh")?.ClassName == "SkeletalMesh";
    }

    internal static int GetDialogueActorClassPriority(string className)
    {
        if (string.IsNullOrWhiteSpace(className)) return 100;
        if (className.Contains("StuntActor", StringComparison.OrdinalIgnoreCase)) return 0;
        if (className.Contains("BioPawn", StringComparison.OrdinalIgnoreCase)) return 1;
        if (className.Contains("SFXPawn", StringComparison.OrdinalIgnoreCase)) return 2;
        if (className.EndsWith("Pawn", StringComparison.OrdinalIgnoreCase)) return 3;
        if (className.Contains("SFXSkeletalMeshActor", StringComparison.OrdinalIgnoreCase)) return 4;
        if (className.Contains("SkeletalMeshActor", StringComparison.OrdinalIgnoreCase)) return 5;
        return 50;
    }

    internal static int GetDialogueHenchmanActorClassPriority(string className)
    {
        if (string.IsNullOrWhiteSpace(className)) return 100;
        if (className.Contains("BioPawn", StringComparison.OrdinalIgnoreCase)) return 0;
        if (className.Contains("SFXPawn", StringComparison.OrdinalIgnoreCase)) return 1;
        if (className.EndsWith("Pawn", StringComparison.OrdinalIgnoreCase)) return 2;
        if (className.Contains("StuntActor", StringComparison.OrdinalIgnoreCase)) return 3;
        if (className.Contains("SFXSkeletalMeshActor", StringComparison.OrdinalIgnoreCase)) return 4;
        if (className.Contains("SkeletalMeshActor", StringComparison.OrdinalIgnoreCase)) return 5;
        return 50;
    }

    internal static int GetDialogueHenchmanActorTypePriority(string className)
    {
        if (string.IsNullOrWhiteSpace(className)) return 100;
        if (className.Contains("BioPawn", StringComparison.OrdinalIgnoreCase)
            || className.Contains("SFXPawn", StringComparison.OrdinalIgnoreCase)
            || className.EndsWith("Pawn", StringComparison.OrdinalIgnoreCase)) return 0;
        if (className.Contains("StuntActor", StringComparison.OrdinalIgnoreCase)) return 1;
        if (className.Contains("SkeletalMeshActor", StringComparison.OrdinalIgnoreCase)) return 2;
        return 50;
    }

    internal static (int Mod, int Dlc, int Class, int Context) GetDialogueActorUsagePriority(TagUsage usage) =>
        (usage.IsInMod ? 1 : 0,
            usage.IsInDLC ? 1 : 0,
            GetDialogueActorClassPriority(usage.ClassName),
            usage.Context == TagUsageContext.TaggedObject ? 0 : 1);

    internal static (int Type, int Mod, int Dlc, int Class, int Context) GetDialogueHenchmanActorUsagePriority(
        TagUsage usage) =>
        (GetDialogueHenchmanActorTypePriority(usage.ClassName),
            usage.IsInMod ? 1 : 0,
            usage.IsInDLC ? 1 : 0,
            GetDialogueHenchmanActorClassPriority(usage.ClassName),
            usage.Context == TagUsageContext.TaggedObject ? 0 : 1);

    private DialogueActorConstructionCache BuildDialogueActorConstruction(string actorTag, ExportEntry sourceActor)
    {
        var construction = new DialogueActorConstructionCache
        {
            ActorTag = actorTag,
            SourceActor = CreateExportReference(sourceActor),
        };
        var components = new List<(PreviewActorModelComponent Kind, string SlotName, ExportEntry Export)>();
        var seenComponents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        AddActorComponent(PreviewActorModelComponent.Body,
            "BodyMesh", FindInheritedObjectExport(sourceActor, "BodyMesh", "SkeletalMeshComponent", "Mesh"));
        AddActorComponent(PreviewActorModelComponent.Head,
            "HeadMesh", FindInheritedObjectExport(sourceActor, "HeadMesh", "m_oHeadMesh"));
        AddActorComponent(PreviewActorModelComponent.Hair,
            "HairMesh", FindInheritedObjectExport(sourceActor, "HairMesh", "m_oHairMesh"));

        foreach ((string propertyName, ExportEntry component) in EnumerateInheritedObjectExports(sourceActor)
                     .Where(pair => pair.Export?.IsA("SkeletalMeshComponent") == true))
        {
            AddActorComponent(GetComponentKind(propertyName), propertyName, component);
        }
        foreach ((string propertyName, ExportEntry component) in EnumerateInheritedObjectArrayExports(sourceActor)
                     .Where(pair => pair.Export?.IsA("SkeletalMeshComponent") == true))
        {
            AddActorComponent(GetComponentKind(propertyName), propertyName, component);
        }

        ExportEntry morphHead = FindMorphExport(sourceActor, "MorphHead")
                                ?? components.Select(component => FindMorphExport(component.Export,
                                        "MorphHead"))
                                    .FirstOrDefault(morph => morph is not null);
        bool hasSeparateHead = components.Any(component => component.Kind == PreviewActorModelComponent.Head);
        foreach ((PreviewActorModelComponent componentKind, string slotName, ExportEntry component) in components)
        {
            ExportEntry meshExport = component.ClassName == "SkeletalMesh"
                ? component
                : FindInheritedObjectExport(component, "SkeletalMesh");
            if (meshExport?.ClassName != "SkeletalMesh")
            {
                continue;
            }
            ExportEntry componentMorph = FindMorphExport(component, "MorphHead") ?? morphHead;
            bool isPrimaryHead = componentKind == PreviewActorModelComponent.Head
                                 && slotName.Equals("HeadMesh", StringComparison.OrdinalIgnoreCase);
            bool isMorphFollower = componentKind == PreviewActorModelComponent.Hair
                                   && slotName.Equals("HairMesh", StringComparison.OrdinalIgnoreCase);
            bool isSinglePawnMesh = componentKind == PreviewActorModelComponent.Body && !hasSeparateHead;
            bool applyMorph = isPrimaryHead || isMorphFollower || isSinglePawnMesh;
            construction.Meshes.Add(new DialogueActorMeshCache
            {
                Component = componentKind,
                SlotName = slotName,
                ComponentExport = CreateExportReference(component),
                MeshExport = CreateExportReference(meshExport),
                MaterialOverrides = FindInheritedObjectArrayExports(component, "Materials")
                    .Select(CreateExportReference).ToList(),
                MorphHead = applyMorph ? CreateExportReference(componentMorph) : null,
                UseStoredMorphLods = isPrimaryHead || isSinglePawnMesh,
                LocalTransform = DialogueMatrixCache.FromMatrix(GetDialogueComponentLocalTransform(
                    sourceActor, componentKind, component)),
            });
        }

        construction.FaceFxAsset = CreateExportReference(FindFaceFxAsset(sourceActor,
            components.Select(component => component.Export)
                .Concat(construction.Meshes.Select(mesh => ResolveExportReference(mesh.MeshExport,
                    required: false)))));
        return construction;

        PreviewActorModelComponent GetComponentKind(string propertyName)
        {
            string name = propertyName ?? string.Empty;
            if (name.Equals("HeadMesh", StringComparison.OrdinalIgnoreCase)
                || name.Equals("m_oHeadMesh", StringComparison.OrdinalIgnoreCase))
            {
                return PreviewActorModelComponent.Head;
            }
            if (name.Equals("HairMesh", StringComparison.OrdinalIgnoreCase)
                || name.Equals("m_oHairMesh", StringComparison.OrdinalIgnoreCase))
            {
                return PreviewActorModelComponent.Hair;
            }
            return components.Any(existing => existing.Kind == PreviewActorModelComponent.Body)
                ? PreviewActorModelComponent.Hair
                : PreviewActorModelComponent.Body;
        }

        void AddActorComponent(PreviewActorModelComponent kind, string slotName, ExportEntry component)
        {
            if (component is null) return;
            string exportKey = $"{component.FileRef.FilePath}|{component.UIndex}";
            if (!seenComponents.Add(exportKey)) return;
            string uniqueSlot = string.IsNullOrWhiteSpace(slotName) ? kind.ToString() : slotName;
            if (components.Any(existing => existing.SlotName.Equals(uniqueSlot,
                    StringComparison.OrdinalIgnoreCase)))
            {
                uniqueSlot = $"{uniqueSlot}:{component.UIndex}";
            }
            components.Add((kind, uniqueSlot, component));
        }
    }

    private static Matrix4x4 GetDialogueComponentLocalTransform(ExportEntry sourceActor,
        PreviewActorModelComponent componentKind, ExportEntry component)
    {
        return StageBoneOriginResolver.ComposeDialogueActorComponentLocalTransform(sourceActor,
            componentKind == PreviewActorModelComponent.Body, component.GetCondensedProperties());
    }

    private ExportEntry FindFaceFxAsset(ExportEntry actor, IEnumerable<ExportEntry> relatedExports)
    {
        foreach (ExportEntry source in new[] { actor }.Concat(relatedExports).Where(export => export is not null))
        {
            if (FindFaceFxAssetReference(source) is { } directAsset)
            {
                return directAsset;
            }

            // SFXPawns and SFXStuntActors normally obtain their facial graph from an inherited
            // SFXModule_Conversation in Modules. The pawn itself therefore has no FaceFX object
            // property even though the in-game actor has a valid m_pDefaultFaceFXAsset.
            foreach (ExportEntry module in FindInheritedObjectArrayExports(source, "Modules")
                         .Where(export => export is not null))
            {
                if (FindFaceFxAssetReference(module) is { } moduleAsset)
                {
                    return moduleAsset;
                }
            }
        }
        return null;
    }

    private ExportEntry FindFaceFxAssetReference(ExportEntry source) =>
        EnumerateInheritedObjectExports(source)
            .FirstOrDefault(pair => pair.PropertyName.Contains("FaceFX", StringComparison.OrdinalIgnoreCase)
                                    && pair.Export?.ClassName == "FaceFXAsset")
            .Export;

    private ExportEntry FindMorphExport(ExportEntry source, string propertyName)
    {
        ExportEntry export = FindInheritedObjectExport(source, propertyName);
        return export?.ClassName == "BioMorphFace" ? export : null;
    }

    private ExportEntry FindInheritedObjectExport(ExportEntry source, params string[] propertyNames)
    {
        foreach (ExportEntry current in EnumeratePreviewArchetypeChain(source))
        {
            PropertyCollection properties = current.GetProperties();
            foreach (string propertyName in propertyNames)
            {
                if (properties.GetProp<ObjectProperty>(propertyName) is { Value: not 0 } reference
                    && RenderContext.ResolveExportCached(current.FileRef, reference.Value) is { } export)
                {
                    return export;
                }
            }
        }
        return null;
    }

    private IEnumerable<ExportEntry> FindInheritedObjectArrayExports(ExportEntry source, string propertyName)
    {
        foreach (ExportEntry current in EnumeratePreviewArchetypeChain(source))
        {
            if (current.GetProperties().GetProp<ArrayProperty<ObjectProperty>>(propertyName) is not { } references)
            {
                continue;
            }
            foreach (ObjectProperty reference in references)
            {
                yield return reference.Value == 0
                    ? null
                    : RenderContext.ResolveExportCached(current.FileRef, reference.Value);
            }
            yield break;
        }
    }

    private IEnumerable<(string PropertyName, ExportEntry Export)> EnumerateInheritedObjectExports(ExportEntry source)
    {
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ExportEntry current in EnumeratePreviewArchetypeChain(source))
        {
            foreach (ObjectProperty property in current.GetProperties().OfType<ObjectProperty>())
            {
                string propertyName = property.Name.Instanced;
                if (property.Value != 0 && seenNames.Add(propertyName)
                    && RenderContext.ResolveExportCached(current.FileRef, property.Value) is { } export)
                {
                    yield return (propertyName, export);
                }
            }
        }
    }

    private IEnumerable<(string PropertyName, ExportEntry Export)> EnumerateInheritedObjectArrayExports(
        ExportEntry source)
    {
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ExportEntry current in EnumeratePreviewArchetypeChain(source))
        {
            foreach (ArrayProperty<ObjectProperty> property in current.GetProperties()
                         .OfType<ArrayProperty<ObjectProperty>>())
            {
                string propertyName = property.Name.Instanced;
                if (!seenNames.Add(propertyName)) continue;
                for (int index = 0; index < property.Count; index++)
                {
                    ObjectProperty item = property[index];
                    if (item.Value != 0 && RenderContext.ResolveExportCached(current.FileRef, item.Value) is { } export)
                    {
                        yield return ($"{propertyName}[{index}]", export);
                    }
                }
            }
        }
    }

    private IEnumerable<ExportEntry> EnumeratePreviewArchetypeChain(ExportEntry source)
    {
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (ExportEntry current = source; current is not null;)
        {
            string key = $"{current.FileRef.FilePath}|{current.UIndex}";
            if (!visited.Add(key)) yield break;
            yield return current;
            current = current.Archetype switch
            {
                ExportEntry archetype => archetype,
                ImportEntry import => RenderContext.ResolveExportCached(import),
                _ => null,
            };
        }
    }

    private HashSet<PreviewActorModelComponent> LoadCachedActorConstruction(int actorIndex,
        PreviewActorConfiguration actor)
    {
        var loaded = new HashSet<PreviewActorModelComponent>();
        ExportEntry appearanceMorph = (actor.Construction?.Meshes ?? [])
            .Select(mesh => ResolveExportReference(mesh.MorphHead, required: false))
            .FirstOrDefault(morph => morph?.ClassName == "BioMorphFace");
        Matrix4x4? bodyLocalTransform = actor.Construction?.Meshes
            .FirstOrDefault(mesh => mesh.Component == PreviewActorModelComponent.Body)
            ?.LocalTransform?.ToMatrix();
        ExportEntry sourceActorExport = ResolveExportReference(actor.Construction?.SourceActor, required: false);
        foreach (DialogueActorMeshCache mesh in (actor.Construction?.Meshes ?? []).OrderBy(mesh => mesh.Component))
        {
            ExportEntry meshExport = ResolveExportReference(mesh.MeshExport, required: false);
            if (meshExport?.ClassName != "SkeletalMesh")
            {
                continue;
            }
            IReadOnlyList<IEntry> materialOverrides = mesh.MaterialOverrides
                .Select(reference => ResolveExportReference(reference, required: false))
                .Cast<IEntry>().ToArray();
            ExportEntry morphHead = ResolveExportReference(mesh.MorphHead, required: false);
            ExportEntry componentExport = ResolveExportReference(mesh.ComponentExport, required: false);
            try
            {
                LoadPreviewActorModel(actorIndex, mesh.Component, meshExport, materialOverrides, morphHead,
                    appearanceMorph, mesh.UseStoredMorphLods, mesh.SlotName, bodyLocalTransform,
                    sourceActorExport, componentExport);
                SetPreviewActorModelName(actor, mesh.Component, meshExport.ObjectNameString);
                loaded.Add(mesh.Component);
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException
                                              or NotSupportedException)
            {
                // Fall back to the cached model name through the asset database below.
            }
        }
        return loaded;
    }

    private bool TryLoadPreviewActorModel(int actorIndex, PreviewActorModelComponent component,
        MeshRecord meshRecord, bool baseGameOnly, out string error, bool allowModFallback = true)
    {
        error = null;
        if (CurrentLoadedExport is null || previewAssetDatabase is null)
        {
            error = "The actor model database is not loaded.";
            return false;
        }

        if (previewAssetFilePaths.Count == 0)
        {
            error = $"The configured {CurrentLoadedExport.Game} game directory could not be found.";
            return false;
        }

        string lastError = null;
        bool[] passes = baseGameOnly
            ? (allowModFallback ? [true, false] : [true])
            : [false];
        foreach (bool requireBaseGame in passes)
        {
            foreach (MeshUsage usage in PreviewActorModelDefaults.GetUsages(meshRecord, previewAssetDatabase, requireBaseGame))
            {
                if (usage.FileKey < 0 || usage.FileKey >= previewAssetFiles.Count)
                {
                    continue;
                }

                if (!previewAssetFilePaths.TryGetValue(usage.FileKey, out string filePath))
                {
                    continue;
                }

                try
                {
                    IMEPackage meshPackage = previewActorGesturePackageCache.GetCachedPackage(filePath);
                    if (!meshPackage.IsUExport(usage.UIndex))
                    {
                        continue;
                    }

                    ExportEntry meshExport = meshPackage.GetUExport(usage.UIndex);
                    if (!string.Equals(meshExport.ClassName, "SkeletalMesh", StringComparison.OrdinalIgnoreCase))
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
                catch (Exception exception)
                {
                    lastError = $"Unable to render {meshRecord.MeshName}: {exception.Message}";
                    System.Diagnostics.Debug.WriteLine($"CurveEditor3D: {lastError} ({filePath})");
                }
            }
        }

        error = lastError ?? $"No installed package containing {meshRecord.MeshName} could be resolved.";
        return false;
    }

    private void InitializePreviewActorLayout(MEGame game)
    {
        if (previewActorGame == game)
        {
            return;
        }

        SavePreviewActorLayout();
        if (generatedDialogueActorConfiguration is not null)
        {
            generatedDialogueActorConfiguration.StageContext.Dispose();
            generatedDialogueActorConfiguration = null;
            dialoguePreviewActorTagAliases.Clear();
            dialogueResolvedExportCache.Clear();
            ActorPlaybackTrackZCheckBox.IsEnabled = true;
        }
        ClearPreviewActorModels();
        previewActors.Clear();
        previewActorGestureAssignments.Clear();
        previewActorTrackAssignments.Clear();
        previewActorGame = game;
        previewAssetDatabase = null;
        previewAssetFiles = [];
        previewAssetFilePaths = [];
        PreviewActorTextBox.Clear();
        PreviewActorHeadTextBox.Clear();
        PreviewActorHairTextBox.Clear();
        if (dialogueNodePreview is not null)
        {
            InitializeDialoguePreviewActors();
        }
        else
        {
            LoadPreviewActorLayout();
        }
        _ = InitializePreviewActorModelsAsync();
    }

    private void InitializeDialoguePreviewActors(DialogueNodePreviewConfiguration configuration = null)
    {
        configuration ??= dialogueNodePreview;
        Dictionary<string, DialogueActorConstructionCache> cachedConstructions = configuration.CachePreset?.Actors
            .Where(actor => !string.IsNullOrWhiteSpace(actor.ActorTag))
            .ToDictionary(actor => actor.ActorTag, StringComparer.OrdinalIgnoreCase) ?? [];
        foreach (DialogueNodePreviewActor previewActor in configuration.Actors
                     .Where(actor => !string.IsNullOrWhiteSpace(actor.ActorTag))
                     .DistinctBy(actor => actor.ActorTag, StringComparer.OrdinalIgnoreCase))
        {
            bool isPlayer = string.Equals(previewActor.ActorTag, "player", StringComparison.OrdinalIgnoreCase);
            DialoguePreviewPlayerSelection player = configuration.PlayerSelection;
            cachedConstructions.TryGetValue(previewActor.ActorTag, out DialogueActorConstructionCache construction);
            if (isPlayer && configuration.CachePreset?.PlayerGender != player.Gender)
            {
                construction = null;
            }
            previewActors.Add(new PreviewActorConfiguration
            {
                ActorTag = previewActor.ActorTag,
                DisplayName = previewActor.ActorTag,
                BaseGameModelsOnly = isPlayer,
                ModelName = isPlayer ? player.BodyModelName : GetCachedActorModelName(construction,
                    PreviewActorModelComponent.Body),
                HeadModelName = isPlayer ? player.HeadModelName : GetCachedActorModelName(construction,
                    PreviewActorModelComponent.Head),
                HairModelName = isPlayer ? player.HairModelName : GetCachedActorModelName(construction,
                    PreviewActorModelComponent.Hair),
                FaceFxAssetName = isPlayer ? player.AssetName : construction?.FaceFxAsset?.InstancedFullPath?
                    .Split('.').LastOrDefault(),
                Construction = isPlayer
                    ? construction ?? new DialogueActorConstructionCache { ActorTag = previewActor.ActorTag }
                    : construction,
                Origin = previewActor.Origin,
            });
        }

        AssignDialoguePreviewTrackMoves();
        PreviewActorListBox.SelectedIndex = previewActors.Count > 0 ? 0 : -1;
        PreviewActorConfiguration speakingActor = previewActors.FirstOrDefault(IsDialogueNodeSpeaker);
        if (speakingActor is not null)
        {
            PreviewActorListBox.SelectedItem = speakingActor;
        }
        DialoguePreviewActorListBox.SelectedIndex = PreviewActorListBox.SelectedIndex;
        PreviewActorGestureComboBox.Items.Refresh();
    }

    private static string GetCachedActorModelName(DialogueActorConstructionCache construction,
        PreviewActorModelComponent component) => construction?.Meshes
        .FirstOrDefault(mesh => mesh.Component == component)?.MeshExport?.InstancedFullPath?
        .Split('.').LastOrDefault();

    private void BuildDialoguePreviewActorTagAliases(IReadOnlyList<DialogueNodePreviewActor> actors,
        StageConversationContext stageContext)
    {
        dialoguePreviewActorTagAliases.Clear();
        Dictionary<string, HashSet<string>> stageAliases = BuildActorTagAliases(
            actors.Select(actor => actor.ActorTag), stageContext.ActorOrigins);
        foreach (DialogueNodePreviewActor actor in actors)
        {
            HashSet<string> aliases = stageAliases.GetValueOrDefault(actor.ActorTag)
                                      ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            aliases.Add(actor.ActorTag);
            aliases.UnionWith(actor.Aliases ?? []);
            dialoguePreviewActorTagAliases[actor.ActorTag] = aliases;
        }
    }

    internal static Dictionary<string, HashSet<string>> BuildActorTagAliases(IEnumerable<string> actorTags,
        IReadOnlyDictionary<string, CameraOrigin> actorOrigins)
    {
        var result = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (string actorTag in actorTags.Where(tag => !string.IsNullOrWhiteSpace(tag))
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var aliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { actorTag };
            if (actorOrigins.TryGetValue(actorTag, out CameraOrigin actorOrigin))
            {
                foreach ((string authoredTag, CameraOrigin authoredOrigin) in actorOrigins)
                {
                    // StartConversation exposes both its generic Owner/Player slot and the linked
                    // actor's real tag. Identical slot transforms make that relationship explicit.
                    if (HaveEquivalentActorAliasOrigins(actorOrigin, authoredOrigin))
                    {
                        aliases.Add(authoredTag);
                    }
                }
            }
            result[actorTag] = aliases;
        }
        return result;
    }

    private static bool HaveEquivalentActorAliasOrigins(CameraOrigin left, CameraOrigin right) =>
        Vector3.DistanceSquared(left.Location, right.Location) <= 0.0001f
        && Vector3.DistanceSquared(left.Rotation, right.Rotation) <= 0.0001f;

    private bool ActorTagMatches(string authoredTag, string actorTag)
        => ActorTagMatchesAlias(authoredTag, actorTag, dialoguePreviewActorTagAliases);

    internal static bool ActorTagMatchesAlias(string authoredTag, string actorTag,
        IReadOnlyDictionary<string, HashSet<string>> actorAliases)
    {
        if (string.IsNullOrWhiteSpace(authoredTag) || string.IsNullOrWhiteSpace(actorTag)
            || authoredTag.Equals("None", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        if (string.Equals(authoredTag, actorTag, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        return actorAliases.TryGetValue(actorTag, out HashSet<string> aliases)
               && aliases.Contains(authoredTag);
    }

    private void AssignDialoguePreviewTrackMoves()
    {
        previewActorTrackAssignments.Clear();
        ExportEntry[] cameraTrackMoves = dialoguePreviewCameraActors
            .Where(option => option?.TrackMove is not null)
            .Select(option => option.TrackMove)
            .ToArray();
        foreach (PreviewActorConfiguration actor in previewActors)
        {
            TrackMovePlaybackOption trackMove = availableTrackMoves
                .Where(option => IsEligibleActorTrackMove(option.TrackMove, cameraTrackMoves))
                .Where(option => IsEligibleActorTrackGroup(option.Group, actor.ActorTag))
                .Select(option => new { Option = option, Score = GetActorGroupMatchScore(option.Group, actor.ActorTag) })
                .Where(candidate => candidate.Score > 0)
                .OrderByDescending(candidate => candidate.Score)
                // A Matinee group can contain more than one TrackMove. The stunt actor is driven by
                // the authored spline, so prefer the track that actually changes position instead of
                // whichever track happened to be serialized first in InterpTracks.
                .ThenByDescending(candidate => GetAuthoredMovementRank(candidate.Option))
                .Select(candidate => candidate.Option)
                .FirstOrDefault();
            if (trackMove is not null)
            {
                previewActorTrackAssignments[actor] = trackMove;
            }
        }
    }

    private static int GetAuthoredMovementRank(TrackMovePlaybackOption trackMove)
    {
        IReadOnlyList<InterpCurvePoint<Vector3>> points = trackMove?.Model?.PositionTrack?.Points;
        if (points is not { Count: > 0 })
        {
            return 0;
        }
        if (points.Count == 1)
        {
            return 1;
        }

        Vector3 first = points[0].OutVal;
        return points.Skip(1).Any(point => Vector3.DistanceSquared(first, point.OutVal) > 0.0001f)
            ? 3
            : 2;
    }

    private int GetActorGroupMatchScore(ExportEntry group, string actorTag)
    {
        if (group is null || string.IsNullOrWhiteSpace(actorTag) || !IsActorMatchingInterpGroup(group))
        {
            return 0;
        }

        bool groupNameMatches = ActorTagMatches(GetInterpGroupName(group), actorTag);
        bool findActorMatches = ActorTagMatches(
            group.GetProperty<NameProperty>("m_nmSFXFindActor")?.Value.Instanced, actorTag);
        return (groupNameMatches ? 1 : 0) + (findActorMatches ? 2 : 0);
    }

    private void LoadPreviewActorLayout()
    {
        try
        {
            if (File.Exists(SavedPreviewActorsPath))
            {
                List<PreviewActorConfiguration> actors = JsonConvert.DeserializeObject<List<PreviewActorConfiguration>>(
                    File.ReadAllText(SavedPreviewActorsPath));
                if (actors is { Count: > 0 })
                {
                    foreach (PreviewActorConfiguration actor in actors)
                    {
                        actor.ModelName ??= PreviewActorModelDefaults.BodyMeshName;
                        actor.HeadModelName ??= PreviewActorModelDefaults.HeadMeshName;
                        actor.HairModelName ??= PreviewActorModelDefaults.HairMeshName;
                        previewActors.Add(actor);
                    }
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            SetPreviewActorStatus($"Saved actor layout could not be loaded: {exception.Message}");
        }

        RenumberPreviewActors();
        PreviewActorListBox.SelectedIndex = previewActors.Count > 0 ? 0 : -1;
        PreviewActorGestureComboBox.Items.Refresh();
    }

    private void SavePreviewActorLayout()
    {
        if (previewActorGame == MEGame.Unknown || ActiveDialogueActorConfiguration is not null)
        {
            return;
        }

        try
        {
            File.WriteAllText(SavedPreviewActorsPath,
                JsonConvert.SerializeObject(previewActors.ToList(), Formatting.Indented));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            SetPreviewActorStatus($"Actor layout could not be saved: {exception.Message}");
        }
    }

    private void AddDefaultPreviewActor()
    {
        CameraOrigin origin = SelectedKeyframe is null
            ? new CameraOrigin(RenderContext.Camera.Position, Vector3.Zero)
            : new CameraOrigin(SelectedKeyframe.Location, SelectedKeyframe.Rotation);
        var actor = new PreviewActorConfiguration
        {
            ModelName = PreviewActorModelDefaults.BodyMeshName,
            HeadModelName = PreviewActorModelDefaults.HeadMeshName,
            HairModelName = PreviewActorModelDefaults.HairMeshName,
            Origin = origin
        };
        previewActors.Add(actor);
        if (previewActors.Count == 1 && primaryTrackMove is not null)
        {
            previewActorTrackAssignments[actor] = primaryTrackMove;
        }
        RenumberPreviewActors();
        PreviewActorListBox.SelectedItem = actor;
        RefreshKeyframeTrackMoveTabs();
    }

    private void AddPreviewActor_Click(object sender, RoutedEventArgs e)
    {
        AddDefaultPreviewActor();
        LoadSelectedPreviewActorModel();
        SavePreviewActorLayout();
        SceneViewer.MarkRenderDirty();
    }

    private void RemovePreviewActor_Click(object sender, RoutedEventArgs e)
    {
        if (selectedPreviewActor is null)
        {
            return;
        }

        PreviewActorConfiguration actorToRemove = selectedPreviewActor;
        if (isPlayingActor && playbackActors.Any(state => ReferenceEquals(state.Actor, actorToRemove)))
        {
            StopPlayback();
        }

        int removedIndex = previewActors.IndexOf(actorToRemove);
        previewActorAnimationStates.Remove(actorToRemove);
        previewActorGestureAssignments.Remove(actorToRemove);
        previewActorTrackAssignments.Remove(actorToRemove);
        previewActors.RemoveAt(removedIndex);
        RemovePreviewActorModel(removedIndex);
        RenumberPreviewActors();
        PreviewActorListBox.SelectedIndex = Math.Min(removedIndex, previewActors.Count - 1);
        RefreshKeyframeTrackMoveTabs();
        SavePreviewActorLayout();
    }

    private void ClearPreviewActors_Click(object sender, RoutedEventArgs e)
    {
        ClearPreviewActors(releaseGeneratedConfiguration: true);
        SetPreviewActorStatus("Preview actors cleared.");
        SavePreviewActorLayout();
    }

    private void ClearPreviewActors(bool releaseGeneratedConfiguration)
    {
        if (isPlayingActor)
        {
            StopPlayback();
        }
        previewActors.Clear();
        previewActorGestureAssignments.Clear();
        previewActorTrackAssignments.Clear();
        ClearPreviewActorModels();
        RenumberPreviewActors();
        PreviewActorListBox.SelectedIndex = -1;
        RefreshKeyframeTrackMoveTabs();
        if (releaseGeneratedConfiguration && generatedDialogueActorConfiguration is not null)
        {
            generatedDialogueActorConfiguration.StageContext.Dispose();
            generatedDialogueActorConfiguration = null;
            dialoguePreviewActorTagAliases.Clear();
            dialogueResolvedExportCache.Clear();
            ActorPlaybackTrackZCheckBox.IsEnabled = true;
        }
    }

    private void RenumberPreviewActors()
    {
        for (int index = 0; index < previewActors.Count; index++)
        {
            previewActors[index].DisplayName = string.IsNullOrWhiteSpace(previewActors[index].ActorTag)
                ? $"Actor {index + 1}"
                : previewActors[index].ActorTag;
        }
        PreviewActorListBox.Items.Refresh();
        RemovePreviewActorButton.IsEnabled = previewActors.Count > 0;
    }

    private void PreviewActorModel_Select_Click(object sender, RoutedEventArgs e)
    {
        if (updatingPreviewActorControls || selectedPreviewActor is null
            || sender is not Button { Tag: string componentName }
            || !Enum.TryParse(componentName, out PreviewActorModelComponent component))
        {
            return;
        }
        MeshRecord meshRecord = PreviewActorModelDefaults.SelectMesh(this, previewActorMeshes, component,
            GetPreviewActorModelName(selectedPreviewActor, component));
        if (meshRecord is null) return;

        int actorIndex = previewActors.IndexOf(selectedPreviewActor);
        if (PreviewActorModelDefaults.IsNone(meshRecord))
        {
            previewActorModels.ElementAtOrDefault(actorIndex)?.Remove(component);
            SetPreviewActorModelName(selectedPreviewActor, component, string.Empty);
            SetPreviewActorStatus($"{selectedPreviewActor.DisplayName} {component.ToString().ToLowerInvariant()}: None");
            SavePreviewActorLayout();
            SceneViewer.MarkRenderDirty();
            return;
        }
        if (!TryLoadPreviewActorModel(actorIndex, component, meshRecord, false, out string error))
        {
            SetPreviewActorStatus(error);
            return;
        }

        SetPreviewActorModelName(selectedPreviewActor, component, meshRecord.MeshName);
        SetPreviewActorStatus($"{selectedPreviewActor.DisplayName} {component.ToString().ToLowerInvariant()}: {meshRecord.MeshName}");
        SavePreviewActorLayout();
        SceneViewer.MarkRenderDirty();
    }

    private void LoadSelectedPreviewActorModel()
    {
        if (selectedPreviewActor is null || previewActorMeshes.Count == 0)
        {
            return;
        }
        int actorIndex = previewActors.IndexOf(selectedPreviewActor);
        foreach (PreviewActorModelComponent component in Enum.GetValues<PreviewActorModelComponent>())
        {
            MeshRecord mesh = FindConfiguredPreviewActorMesh(previewActorMeshes, selectedPreviewActor, component);
            if (mesh is not null)
            {
                TryLoadPreviewActorModel(actorIndex, component, mesh, false, out _);
            }
        }
    }

    private static MeshRecord FindConfiguredPreviewActorMesh(IEnumerable<MeshRecord> meshes,
        PreviewActorConfiguration actor, PreviewActorModelComponent component) =>
        meshes.FirstOrDefault(mesh => string.Equals(mesh.MeshName, GetPreviewActorModelName(actor, component),
            StringComparison.OrdinalIgnoreCase));

    private static string GetPreviewActorModelName(PreviewActorConfiguration actor,
        PreviewActorModelComponent component) => component switch
    {
        PreviewActorModelComponent.Body => actor.ModelName,
        PreviewActorModelComponent.Head => actor.HeadModelName,
        PreviewActorModelComponent.Hair => actor.HairModelName,
        _ => null
    };

    private static void SetPreviewActorModelName(PreviewActorConfiguration actor,
        PreviewActorModelComponent component, string modelName)
    {
        switch (component)
        {
            case PreviewActorModelComponent.Body: actor.ModelName = modelName; break;
            case PreviewActorModelComponent.Head: actor.HeadModelName = modelName; break;
            case PreviewActorModelComponent.Hair: actor.HairModelName = modelName; break;
        }
    }

    private void ConfigureKeyframeContextMenu()
    {
        KeyframeList.PreviewMouseRightButtonDown += KeyframeList_PreviewMouseRightButtonDown;
        KeyframeList.ContextMenu = CreateKeyframeContextMenu();
    }

    private ContextMenu CreateKeyframeContextMenu()
    {
        var menu = new ContextMenu();

        var deleteItem = new MenuItem { Header = "Delete Keyframe" };
        deleteItem.Click += DeleteKeyframe_Click;
        menu.Items.Add(deleteItem);

        var snapCameraItem = new MenuItem { Header = "Snap Camera to Key" };
        snapCameraItem.Click += SnapCameraToKey_Click;
        menu.Items.Add(snapCameraItem);

        menu.Items.Add(new Separator());

        var translateItem = new MenuItem { Header = "Translate" };
        translateItem.Click += TranslateMode_Click;
        menu.Items.Add(translateItem);

        var rollItem = new MenuItem { Header = "ROT Roll (X)", Tag = "X" };
        rollItem.Click += RotateMode_Click;
        menu.Items.Add(rollItem);

        var pitchItem = new MenuItem { Header = "ROT Pitch (Y)", Tag = "Y" };
        pitchItem.Click += RotateMode_Click;
        menu.Items.Add(pitchItem);

        var yawItem = new MenuItem { Header = "ROT Yaw (Z)", Tag = "Z" };
        yawItem.Click += RotateMode_Click;
        menu.Items.Add(yawItem);

        return menu;
    }

    private void OnThemeChanged(object sender, bool isDarkMode)
    {
        BackgroundColor = LevelEditor.GetThemeDefaultBackgroundColor();
    }

    private void LoadCommands()
    {
        DialogueTimelineGoToCommand = new GenericCommand(ToggleDialogueTimelineGoTo,
            () => isDialogueConversationPreview && dialogueTimelineSegments.Count > 0);
        ToggleTranslateCommand = new GenericCommand(() => RenderContext.TransformWidget.Mode = EWidgetMode.Translate);
        ToggleRotateCommand = new GenericCommand(() =>
        {
            RenderContext.TransformWidget.Mode = EWidgetMode.Rotate;
            RenderContext.TransformWidget.VisibleAxes = EWidgetAxis.XYZ;
        });
        ToggleScaleCommand = new GenericCommand(() => RenderContext.TransformWidget.Mode = EWidgetMode.Scale);
        ToggleUniformScaleCommand = new GenericCommand(() => RenderContext.TransformWidget.Mode = EWidgetMode.UniformScale);
        ToggleLocalCoordsCommand = new GenericCommand(() => UseLocalCoordsForWidget = !UseLocalCoordsForWidget);
    }

    private async void CurveEditor3D_Loaded(object sender, RoutedEventArgs e)
    {
        AttachEvents();
        SceneViewer.SetShouldRender(true);
        await RestoreSessionLevelsAsync().ConfigureAwait(true);
    }

    private async Task RestoreSessionLevelsAsync()
    {
        if (sessionLevelsRestored)
        {
            return;
        }

        List<string> paths;
        lock (sessionLevelPathsLock)
        {
            paths = sessionLevelPaths.Where(File.Exists).ToList();
        }
        if (paths.Count == 0)
        {
            return;
        }

        sessionLevelsRestored = true;
        foreach (string path in paths)
        {
            await LoadLevelAsync(path, replace: false, updateSession: false).ConfigureAwait(true);
        }
    }

    private void CurveEditor3D_Unloaded(object sender, RoutedEventArgs e)
    {
        SceneViewer.SetShouldRender(false);
    }

    private void AttachEvents()
    {
        if (eventsAttached)
        {
            return;
        }

        RenderContext.RenderScene += RenderScene;
        RenderContext.SelectHitProxy += SelectHitProxy;
        RenderContext.RightClickHitProxy += RightClickHitProxy;
        RenderContext.SelectActor += IgnoreActorSelection;
        RenderContext.RightClickActor += RightClickActor;
        RenderContext.RightClickViewport += RightClickViewport;
        eventsAttached = true;
    }

    private void DetachEvents()
    {
        if (!eventsAttached)
        {
            return;
        }

        RenderContext.RenderScene -= RenderScene;
        RenderContext.SelectHitProxy -= SelectHitProxy;
        RenderContext.RightClickHitProxy -= RightClickHitProxy;
        RenderContext.SelectActor -= IgnoreActorSelection;
        RenderContext.RightClickActor -= RightClickActor;
        RenderContext.RightClickViewport -= RightClickViewport;
        eventsAttached = false;
    }

    private void SelectHitProxy(IHitProxy hitProxy)
    {
        if (hitProxy is CurveEditor3DKeyframe keyframe)
        {
            SelectedKeyframe = keyframe;
        }
        else if (hitProxy is CurveEditor3DFovKeyframe fovKeyframe)
        {
            SelectedFovKeyframe = fovKeyframe;
        }
    }

    private void RightClickHitProxy(IHitProxy hitProxy)
    {
        if (hitProxy is CurveEditor3DKeyframe keyframe)
        {
            SelectedKeyframe = keyframe;
            ShowKeyframeContextMenu(SceneViewer);
        }
        else if (hitProxy is CurveEditor3DFovKeyframe fovKeyframe)
        {
            SelectedFovKeyframe = fovKeyframe;
        }
        else
        {
            ShowViewportContextMenu(SceneViewer);
        }
    }

    private void IgnoreActorSelection(ActorProxy actor)
    {
        RenderContext.TransformWidget.Attach = CameraFramingMode
            ? null
            : previewActorWidgetActive ? previewActorWidgetTarget : SelectedKeyframe;
    }

    private void RightClickActor(ActorProxy actor)
    {
        ShowViewportContextMenu(SceneViewer);
    }

    private void RightClickViewport()
    {
        ShowViewportContextMenu(SceneViewer);
    }

    private void TranslateMode_Click(object sender, RoutedEventArgs e)
    {
        RenderContext.TransformWidget.Mode = EWidgetMode.Translate;
        RenderContext.TransformWidget.VisibleAxes = EWidgetAxis.XYZ;
        RenderContext.TransformWidget.CurrentAxis = EWidgetAxis.None;
        SceneViewer.MarkRenderDirty();
        SceneViewer.Focus();
    }

    private void RotateMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string axisName }
            || !Enum.TryParse(axisName, out EWidgetAxis axis))
        {
            return;
        }

        RenderContext.TransformWidget.Mode = EWidgetMode.Rotate;
        RenderContext.TransformWidget.VisibleAxes = axis;
        RenderContext.TransformWidget.CurrentAxis = EWidgetAxis.None;
        SceneViewer.MarkRenderDirty();
        SceneViewer.Focus();
    }

    private void LocationScrubAxis_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string axes })
        {
            locationScrubAxes = axes;
        }
    }

    private void LocationScrubThumb_DragStarted(object sender, DragStartedEventArgs e)
    {
        if (SelectedKeyframe is null)
        {
            e.Handled = true;
            return;
        }

        StopPlayback(false);
        locationScrubDragAccumulator = 0;
        locationScrubPreviousHorizontalChange = 0;
    }

    private void LocationScrubThumb_DragDelta(object sender, DragDeltaEventArgs e)
    {
        if (SelectedKeyframe is null || !double.IsFinite(e.HorizontalChange))
        {
            return;
        }

        double horizontalChange = e.HorizontalChange - locationScrubPreviousHorizontalChange;
        locationScrubPreviousHorizontalChange = e.HorizontalChange;
        locationScrubDragAccumulator += horizontalChange;
        double dragStep = SystemParameters.MinimumHorizontalDragDistance;
        int stepCount = (int)(locationScrubDragAccumulator / dragStep);
        if (stepCount == 0)
        {
            return;
        }

        locationScrubDragAccumulator -= stepCount * dragStep;
        float increment = LocationIncrementUpDown.Value ?? 1f;
        float delta = stepCount * increment;
        var locationDelta = new Vector3(
            locationScrubAxes.Contains('X') ? delta : 0,
            locationScrubAxes.Contains('Y') ? delta : 0,
            locationScrubAxes.Contains('Z') ? delta : 0);
        if (LocationScrubAllKeysCheckBox.IsChecked == true)
        {
            ActiveModel.TranslateAllKeyframesInDisplaySpace(locationDelta);
        }
        else
        {
            SelectedKeyframe.DisplayLocation += locationDelta;
        }
    }

    private void LocationScrubThumb_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        SceneViewer.MarkRenderDirty();
    }

    private void RotationDialAxis_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string axis })
        {
            rotationDialAxis = axis;
            UpdateRotationDialIndicator();
        }
    }

    private void RotationDial_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (SelectedKeyframe is null)
        {
            return;
        }

        StopPlayback(false);
        rotationDialPreviousAngle = GetRotationDialPointerAngle(e.GetPosition(RotationDial));
        rotationDialAngleAccumulator = 0;
        rotationDialDragging = RotationDial.CaptureMouse();
        e.Handled = true;
    }

    private void RotationDial_MouseMove(object sender, MouseEventArgs e)
    {
        if (!rotationDialDragging || SelectedKeyframe is null || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        double pointerAngle = GetRotationDialPointerAngle(e.GetPosition(RotationDial));
        double angleDelta = NormalizeAngle(pointerAngle - rotationDialPreviousAngle);
        rotationDialPreviousAngle = pointerAngle;
        rotationDialAngleAccumulator += angleDelta;

        float increment = RotationIncrementUpDown.Value ?? 1f;
        int stepCount = (int)(rotationDialAngleAccumulator / increment);
        if (stepCount == 0)
        {
            return;
        }

        rotationDialAngleAccumulator -= stepCount * increment;
        float rotationDelta = stepCount * increment;
        var rotationDeltaVector = new Vector3(
            rotationDialAxis is nameof(CurveEditor3DKeyframe.Roll) or "All" ? rotationDelta : 0,
            rotationDialAxis is nameof(CurveEditor3DKeyframe.Pitch) or "All" ? rotationDelta : 0,
            rotationDialAxis is nameof(CurveEditor3DKeyframe.Yaw) or "All" ? rotationDelta : 0);
        if (RotationDialAllKeysCheckBox.IsChecked == true)
        {
            ActiveModel.RotateAllKeyframesInDisplaySpace(rotationDeltaVector);
        }
        else
        {
            SelectedKeyframe.SetDisplayRotation(SelectedKeyframe.DisplayRotation + rotationDeltaVector, commit: true);
        }

        UpdateRotationDialIndicator();
        e.Handled = true;
    }

    private void RotationDial_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!rotationDialDragging)
        {
            return;
        }

        rotationDialDragging = false;
        RotationDial.ReleaseMouseCapture();
        SceneViewer.MarkRenderDirty();
        e.Handled = true;
    }

    private void RotationDial_LostMouseCapture(object sender, MouseEventArgs e)
    {
        rotationDialDragging = false;
    }

    private void UpdateRotationDialIndicator()
    {
        if (RotationDialIndicator?.RenderTransform is not System.Windows.Media.RotateTransform indicatorTransform)
        {
            return;
        }

        indicatorTransform.Angle = rotationDialAxis switch
        {
            nameof(CurveEditor3DKeyframe.Pitch) => SelectedKeyframe?.DisplayPitch ?? 0,
            nameof(CurveEditor3DKeyframe.Roll) => SelectedKeyframe?.DisplayRoll ?? 0,
            nameof(CurveEditor3DKeyframe.Yaw) => SelectedKeyframe?.DisplayYaw ?? 0,
            "All" => SelectedKeyframe?.DisplayPitch ?? 0,
            _ => 0
        };
    }

    private static double GetRotationDialPointerAngle(Point pointerPosition)
    {
        double centerX = 60;
        double centerY = 60;
        return Math.Atan2(pointerPosition.Y - centerY, pointerPosition.X - centerX) * 180d / Math.PI + 90d;
    }

    private static double NormalizeAngle(double angle)
    {
        while (angle > 180d) angle -= 360d;
        while (angle < -180d) angle += 360d;
        return angle;
    }

    private void CameraPositionAdjustButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string tag }) return;

        string[] parts = tag.Split(',');
        if (parts.Length != 2 || !float.TryParse(parts[1], out float direction)) return;

        Vector3 position = RenderContext.Camera.Position;
        if (float.TryParse(CameraPositionX, out float x)) position.X = x;
        if (float.TryParse(CameraPositionY, out float y)) position.Y = y;
        if (float.TryParse(CameraPositionZ, out float z)) position.Z = z;

        float delta = CameraPositionStep * direction;
        switch (parts[0])
        {
            case "X":
                position.X += delta;
                break;
            case "Y":
                position.Y += delta;
                break;
            case "Z":
                position.Z += delta;
                break;
            default:
                return;
        }

        CameraPositionX = position.X.ToString("0.##");
        CameraPositionY = position.Y.ToString("0.##");
        CameraPositionZ = position.Z.ToString("0.##");
        MoveCameraToEnteredPosition();
    }

    private void CameraRotationAdjustButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string tag }) return;

        string[] parts = tag.Split(',');
        if (parts.Length != 2 || !float.TryParse(parts[1], out float direction)) return;

        float x = MathUtil.RadiansToDegrees(RenderContext.Camera.Roll);
        float y = MathUtil.RadiansToDegrees(RenderContext.Camera.Pitch);
        float z = MathUtil.RadiansToDegrees(RenderContext.Camera.Yaw);
        if (float.TryParse(CameraRotationX, out float enteredX)) x = enteredX;
        if (float.TryParse(CameraRotationY, out float enteredY)) y = enteredY;
        if (float.TryParse(CameraRotationZ, out float enteredZ)) z = enteredZ;

        float delta = CameraRotationStep * direction;
        switch (parts[0])
        {
            case "X":
                x += delta;
                break;
            case "Y":
                y += delta;
                break;
            case "Z":
                z += delta;
                break;
            default:
                return;
        }

        CameraRotationX = x.ToString("0.##");
        CameraRotationY = y.ToString("0.##");
        CameraRotationZ = z.ToString("0.##");
        MoveCameraToEnteredRotation();
    }

    private bool AreCameraPositionBoxesFocused() => cameraPositionEditorsFocused > 0;

    private bool AreCameraRotationBoxesFocused() => cameraRotationEditorsFocused > 0;

    private void UpdateCameraPositionText()
    {
        if (AreCameraPositionBoxesFocused()) return;

        updatingCameraPositionText = true;
        try
        {
            Vector3 position = RenderContext.Camera.Position;
            CameraPositionX = position.X.ToString("0.##");
            CameraPositionY = position.Y.ToString("0.##");
            CameraPositionZ = position.Z.ToString("0.##");
        }
        finally
        {
            updatingCameraPositionText = false;
        }
    }

    private void UpdateCameraRotationText()
    {
        if (AreCameraRotationBoxesFocused()) return;

        updatingCameraRotationText = true;
        try
        {
            CameraRotationX = MathUtil.RadiansToDegrees(RenderContext.Camera.Roll).ToString("0.##");
            CameraRotationY = MathUtil.RadiansToDegrees(RenderContext.Camera.Pitch).ToString("0.##");
            CameraRotationZ = MathUtil.RadiansToDegrees(RenderContext.Camera.Yaw).ToString("0.##");
        }
        finally
        {
            updatingCameraRotationText = false;
        }
    }

    private void CameraPositionBoxes_KeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Return)
        {
            MoveCameraToEnteredPosition();
            e.Handled = true;
        }
    }

    private void CameraPositionBoxes_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        cameraPositionEditorsFocused++;
    }

    private void CameraPositionBoxes_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        cameraPositionEditorsFocused = Math.Max(0, cameraPositionEditorsFocused - 1);
        if (updatingCameraPositionText) return;

        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (!updatingCameraPositionText && !AreCameraPositionBoxesFocused())
            {
                MoveCameraToEnteredPosition();
            }
        }));
    }

    private void MoveCameraToEnteredPosition()
    {
        if (!float.TryParse(CameraPositionX, out float x)
            || !float.TryParse(CameraPositionY, out float y)
            || !float.TryParse(CameraPositionZ, out float z))
        {
            UpdateCameraPositionText();
            return;
        }

        RenderContext.Camera.Position = new Vector3(x, y, z);
        UpdateCameraPositionText();
        UpdateCameraRotationText();
        SceneViewer?.MarkRenderDirty();
        SceneViewer?.Focus();
    }

    private void CameraRotationBoxes_KeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Return)
        {
            MoveCameraToEnteredRotation();
            e.Handled = true;
        }
    }

    private void CameraRotationBoxes_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        cameraRotationEditorsFocused++;
    }

    private void CameraRotationBoxes_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        cameraRotationEditorsFocused = Math.Max(0, cameraRotationEditorsFocused - 1);
        if (updatingCameraRotationText) return;

        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (!updatingCameraRotationText && !AreCameraRotationBoxesFocused())
            {
                MoveCameraToEnteredRotation();
            }
        }));
    }

    private void MoveCameraToEnteredRotation()
    {
        if (!float.TryParse(CameraRotationX, out float x)
            || !float.TryParse(CameraRotationY, out float y)
            || !float.TryParse(CameraRotationZ, out float z))
        {
            UpdateCameraRotationText();
            return;
        }

        RenderContext.Camera.Roll = MathUtil.DegreesToRadians(x);
        RenderContext.Camera.Pitch = MathUtil.Clamp(MathUtil.DegreesToRadians(y), -MathF.PI / 2 + 0.01f, MathF.PI / 2 - 0.01f);
        RenderContext.Camera.Yaw = MathUtil.DegreesToRadians(z);
        UpdateCameraRotationText();
        SceneViewer?.MarkRenderDirty();
        SceneViewer?.Focus();
    }

    private void CoordinateEditor_GotFocus(object sender, RoutedEventArgs e)
    {
        if (Keyboard.PrimaryDevice.IsKeyDown(Key.Tab) && sender is TextBox textBox)
        {
            textBox.SelectAll();
        }
    }

    private void KeyframeList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (KeyframeList.SelectedItem is CurveEditor3DKeyframe keyframe && keyframe != SelectedKeyframe)
        {
            SelectedKeyframe = keyframe;
        }
    }

    private void KeyframeList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(KeyframeList, e.OriginalSource as DependencyObject) is not ListBoxItem
            { DataContext: CurveEditor3DKeyframe keyframe })
        {
            return;
        }

        StopPlayback();
        SelectedKeyframe = keyframe;
        SnapCameraToKey(keyframe);
        e.Handled = true;
    }

    private void FovKeyframeList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (FovKeyframeList.SelectedItem is CurveEditor3DFovKeyframe keyframe
            && keyframe != SelectedFovKeyframe)
        {
            SelectedFovKeyframe = keyframe;
        }
    }

    private void FovKeyframeEditor_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(FovKeyframeList, e.OriginalSource as DependencyObject) is ListBoxItem
            { DataContext: CurveEditor3DFovKeyframe keyframe })
        {
            SelectedFovKeyframe = keyframe;
        }
    }

    private void PreviewFovKeyframe_Click(object sender, RoutedEventArgs e)
    {
        StopPlayback();
        PreviewSelectedFovKeyframe();
    }

    private void PreviewSelectedFovKeyframe()
    {
        if (SelectedFovKeyframe is not { } keyframe || ActiveTrackMoveOption is not { } trackMove)
        {
            return;
        }

        suppressTrackVisualizationForCameraPreview = true;
        ApplyViewportCameraAtTime(trackMove, keyframe.Time);
        RenderContext.Camera.FocusDepth = 0f;
        UpdateCameraPositionText();
        UpdateCameraRotationText();
        SceneStatus = $"Previewing linked Move + FOV tracks at InVal {keyframe.Time:0.###} ({keyframe.Value:0.##}°).";
        SceneViewer?.MarkRenderDirty();
        SceneViewer?.Focus();
    }

    private void PreviewSelectedCameraTrackValue()
    {
        float? time = SelectedFovKeyframe?.Time ?? SelectedKeyframe?.Time;
        if (time is null || ActiveTrackMoveOption is not { } trackMove)
        {
            return;
        }

        ApplyViewportCameraAtTime(trackMove, time.Value);
        RenderContext.Camera.FocusDepth = 0f;
        UpdateCameraPositionText();
        UpdateCameraRotationText();
    }

    private void ApplyFovKeyframeInVal_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedFovKeyframe is not { } keyframe || ActiveFovModel is not { } fovModel)
        {
            return;
        }

        if (!float.TryParse(SelectedFovKeyframeInVal, NumberStyles.Float, CultureInfo.CurrentCulture,
                out float inVal) || !float.IsFinite(inVal))
        {
            MessageBox.Show("Enter a valid finite InVal.");
            return;
        }

        if (fovModel.HasKeyframeAtTime(inVal, keyframe))
        {
            MessageBox.Show("An FOV key already exists at this InVal.");
            return;
        }

        StopPlayback();
        keyframe.Time = inVal;
        SelectedFovKeyframeInVal = keyframe.Time.ToString(CultureInfo.CurrentCulture);
        SceneStatus = $"Changed FOV key InVal to {keyframe.Time:0.###}.";
    }

    private void FovKeyframeInVal_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        ApplyFovKeyframeInVal_Click(sender, e);
        e.Handled = true;
    }

    private void FovScrubProperty_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string propertyName })
        {
            fovScrubProperty = propertyName;
        }
    }

    private void FovScrubThumb_DragStarted(object sender, DragStartedEventArgs e)
    {
        if (SelectedFovKeyframe is null)
        {
            e.Handled = true;
            return;
        }

        StopPlayback(false);
        fovScrubDragAccumulator = 0;
        fovScrubPreviousHorizontalChange = 0;
    }

    private void FovScrubThumb_DragDelta(object sender, DragDeltaEventArgs e)
    {
        if (SelectedFovKeyframe is not { } keyframe || !double.IsFinite(e.HorizontalChange))
        {
            return;
        }

        double horizontalChange = e.HorizontalChange - fovScrubPreviousHorizontalChange;
        fovScrubPreviousHorizontalChange = e.HorizontalChange;
        fovScrubDragAccumulator += horizontalChange;
        double dragStep = SystemParameters.MinimumHorizontalDragDistance;
        int stepCount = (int)(fovScrubDragAccumulator / dragStep);
        if (stepCount == 0)
        {
            return;
        }

        fovScrubDragAccumulator -= stepCount * dragStep;
        float delta = stepCount * (FovIncrementUpDown.Value ?? 0.1f);
        switch (fovScrubProperty)
        {
            case nameof(CurveEditor3DFovKeyframe.Time):
                float proposedTime = keyframe.Time + delta;
                if (ActiveFovModel?.HasKeyframeAtTime(proposedTime, keyframe) == true)
                {
                    return;
                }
                keyframe.Time = proposedTime;
                SelectedFovKeyframeInVal = keyframe.Time.ToString(CultureInfo.CurrentCulture);
                break;
            case nameof(CurveEditor3DFovKeyframe.ArriveTangent):
                keyframe.ArriveTangent += delta;
                break;
            case nameof(CurveEditor3DFovKeyframe.LeaveTangent):
                keyframe.LeaveTangent += delta;
                break;
            default:
                keyframe.Value += delta;
                break;
        }
    }

    private void FovScrubThumb_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        SceneViewer?.MarkRenderDirty();
    }

    private void AddFovKeyframe_Click(object sender, RoutedEventArgs e)
    {
        StopPlayback();
        if (ActiveFovModel is not { } fovModel)
        {
            return;
        }

        float defaultTime = SelectedFovKeyframe?.Time + 1f
                            ?? SelectedKeyframe?.Time
                            ?? ActiveModel.Keyframes.FirstOrDefault()?.Time
                            ?? 0f;
        string response = PromptDialog.Prompt(
            this,
            "Enter the InVal for the new FOV key.",
            "Add FOV Key",
            defaultTime.ToString(CultureInfo.CurrentCulture),
            selectText: true,
            validator: text =>
            {
                if (!float.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out float value)
                    || !float.IsFinite(value))
                {
                    return (false, "Enter a valid finite number.");
                }
                return fovModel.HasKeyframeAtTime(value)
                    ? (false, "An FOV key already exists at this InVal.")
                    : (true, null);
            });
        if (!float.TryParse(response, NumberStyles.Float, CultureInfo.CurrentCulture, out float inVal))
        {
            return;
        }

        float value = fovModel.Track.Eval(inVal, 60f);
        CurveEditor3DFovKeyframe keyframe = fovModel.AddKeyframe(inVal, value);
        if (keyframe is null)
        {
            return;
        }

        RenderContext.AddHitProxy(keyframe);
        SelectedFovKeyframe = keyframe;
        SceneStatus = $"Added FOV key at InVal {keyframe.Time:0.###}.";
        RefreshFovKeyframePanel();
        SceneViewer?.MarkRenderDirty();
    }

    private void DeleteFovKeyframe_Click(object sender, RoutedEventArgs e)
    {
        StopPlayback();
        if (ActiveFovModel is not { } fovModel || SelectedFovKeyframe is not { } keyframe)
        {
            return;
        }

        RenderContext.RemoveHitProxy(keyframe);
        SelectedFovKeyframe = fovModel.DeleteKeyframe(keyframe);
        SceneStatus = $"{fovModel.Keyframes.Count} FOV key(s) remain.";
        RefreshFovKeyframePanel();
        SceneViewer?.MarkRenderDirty();
    }

    private void ApplyKeyframeInVal_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedKeyframe is not { } keyframe)
        {
            return;
        }

        if (!float.TryParse(SelectedKeyframeInVal, NumberStyles.Float, CultureInfo.CurrentCulture, out float inVal) || !float.IsFinite(inVal))
        {
            MessageBox.Show("Enter a valid finite InVal.");
            return;
        }

        if (ActiveModel.HasKeyframeAtTime(inVal, keyframe))
        {
            MessageBox.Show("A keyframe already exists at this InVal.");
            return;
        }

        StopPlayback();
        keyframe.Time = inVal;
        SelectedKeyframeInVal = keyframe.Time.ToString(CultureInfo.CurrentCulture);
        SceneStatus = $"Changed keyframe InVal to {keyframe.Time:0.###}.";
    }

    private void KeyframeInVal_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        ApplyKeyframeInVal_Click(sender, e);
        e.Handled = true;
    }

    private void AddKeyframe_Click(object sender, RoutedEventArgs e)
    {
        StopPlayback();
        if (SelectedKeyframe is not { } keyframe)
        {
            return;
        }

        float? inVal = PromptForKeyframeInVal(keyframe.Time + 5f);
        if (inVal is null)
        {
            return;
        }

        CurveEditor3DKeyframe newKeyframe = ActiveModel.AddKeyframe(keyframe, inVal.Value);
        if (newKeyframe is null)
        {
            return;
        }

        newKeyframe.SetCoordinateBasis(ActiveTrackCoordinateBasis);
        RenderContext.AddHitProxy(newKeyframe);
        SelectedKeyframe = newKeyframe;
        SceneStatus = $"Added keyframe at InVal {newKeyframe.Time:0.###}; {ActiveModel.Keyframes.Count} trajectory keyframe(s).";
        RefreshKeyframePanel();
        SceneViewer.MarkRenderDirty();
    }

    private float? PromptForKeyframeInVal(float defaultValue)
    {
        string response = PromptDialog.Prompt(
            this,
            "Enter the InVal for the new keyframe.",
            "Add Keyframe",
            defaultValue.ToString(CultureInfo.CurrentCulture),
            selectText: true,
            validator: text =>
            {
                if (!float.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out float value) || !float.IsFinite(value))
                {
                    return (false, "Enter a valid finite number.");
                }

                if (ActiveModel.HasKeyframeAtTime(value))
                {
                    return (false, "A keyframe already exists at this InVal.");
                }

                return (true, null);
            });

        return float.TryParse(response, NumberStyles.Float, CultureInfo.CurrentCulture, out float inVal)
            ? inVal
            : null;
    }

    private void SnapSelectedKeyframeToViewport_Click(object sender, RoutedEventArgs e)
    {
        StopPlayback();
        if (SelectedKeyframe is not { } keyframe)
        {
            return;
        }

        keyframe.Location = pendingViewportSelectedKeyframeLocation;
        SceneStatus = $"Snapped keyframe at InVal {keyframe.Time:0.###} to the viewport cursor.";
    }

    private void SnapSelectedKeyframeToCurrentViewportCursor_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedKeyframe is not { } keyframe)
        {
            return;
        }
        if (!SceneViewer.IsMouseOver)
        {
            SceneStatus = "Move the cursor over the viewport before snapping the selected keyframe.";
            return;
        }

        Point viewportPoint = Mouse.GetPosition(SceneViewer);
        pendingViewportSelectedKeyframeLocation = GetViewportKeyframeLocation(viewportPoint, keyframe.Location);
        SnapSelectedKeyframeToViewport_Click(sender, e);
    }

    private void AddKeyframeAfterLast_Click(object sender, RoutedEventArgs e)
    {
        StopPlayback();
        float? inVal = PromptForKeyframeInVal(ActiveModel.Keyframes[^1].Time + 1f);
        if (inVal is null)
        {
            return;
        }

        CurveEditor3DKeyframe newKeyframe = ActiveModel.AddKeyframeAfterLast(pendingViewportKeyframeLocation, inVal.Value);
        if (newKeyframe is null)
        {
            return;
        }

        newKeyframe.SetCoordinateBasis(ActiveTrackCoordinateBasis);
        RenderContext.AddHitProxy(newKeyframe);
        SelectedKeyframe = newKeyframe;
        SceneStatus = $"Added keyframe at InVal {newKeyframe.Time:0.###}; {ActiveModel.Keyframes.Count} trajectory keyframe(s).";
        RefreshKeyframePanel();
        SceneViewer.MarkRenderDirty();
    }

    private void DeleteKeyframe_Click(object sender, RoutedEventArgs e)
    {
        StopPlayback();
        if (SelectedKeyframe is not { } keyframe)
        {
            return;
        }

        RenderContext.RemoveHitProxy(keyframe);
        SelectedKeyframe = ActiveModel.DeleteKeyframe(keyframe);
        SceneStatus = $"{ActiveModel.Keyframes.Count} trajectory keyframe(s); {levelPaths.Count} level backdrop file(s).";
        RefreshKeyframePanel();
        SceneViewer.MarkRenderDirty();
    }

    private void ShiftInterpTrack_Click(object sender, RoutedEventArgs e)
    {
        StopPlayback();
        if (ActiveTrackMoveExport is not { } activeExport)
        {
            return;
        }

        var dialog = new ShiftInterpTrackDialog(includeTimeOffset: true, includeAnchorObjectMoves: false, "Shift Selected InterpTrackMove")
        {
            Owner = Window.GetWindow(this)
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        ShiftSelectedInterpTrackMove(dialog.Parameters);
    }

    internal bool ShiftSelectedInterpTrackMove(ShiftInterpTrackParameters parameters)
    {
        if (parameters is null || ActiveTrackMoveExport is not { } activeExport || !PackageEditorExperimentsM.CanShiftInterpTrackMove(activeExport))
        {
            return false;
        }

        if (!ActiveModel.AutoCommit && ActiveModel.HasPendingChanges)
        {
            ActiveModel.CommitChanges();
        }

        float selectedTime = SelectedKeyframe?.Time ?? 0f;
        PackageEditorExperimentsM.ShiftInterpTrackMove(activeExport, parameters);
        MarkActiveDialoguePackageEdit(activeExport);
        if (isDialogueConversationPreview)
        {
            BuildDialogueRuntimeActorSnapshots();
        }
        ReloadCurrentExport(selectedTime + parameters.TimeOffset);
        SceneStatus = $"Shifted {ActiveModel.Keyframes.Count} trajectory keyframe(s); {levelPaths.Count} level backdrop file(s).";
        return true;
    }

    private void ShiftAllInterpTracks_Click(object sender, RoutedEventArgs e)
    {
        StopPlayback();
        IReadOnlyList<ExportEntry> targetTracks = GetAllShiftableTrackMoves();
        if (targetTracks.Count == 0)
        {
            return;
        }

        var dialog = new ShiftInterpTrackDialog(includeTimeOffset: true, includeAnchorObjectMoves: true, "Shift All InterpTrackMoves")
        {
            Owner = Window.GetWindow(this)
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        ShiftAllInterpTrackMoves(dialog.Parameters);
    }

    internal IReadOnlyList<ExportEntry> GetAllShiftableTrackMoves()
    {
        var targets = new List<ExportEntry>();
        var seen = new HashSet<int>();

        void AddIfShiftable(ExportEntry candidate)
        {
            if (PackageEditorExperimentsM.CanShiftInterpTrackMove(candidate) && seen.Add(candidate.UIndex))
            {
                targets.Add(candidate);
            }
        }

        foreach (TrackMovePlaybackOption option in availableTrackMoves)
        {
            AddIfShiftable(option.TrackMove);
        }

        ExportEntry activeExport = ActiveTrackMoveExport;
        AddIfShiftable(activeExport);

        ExportEntry interpData = PackageEditorExperimentsM.FindOwningInterpData(activeExport)
            ?? MapDialogueExportToWorkingPackage(dialogueNodePreview?.Node.InterpData);
        if (interpData is not null)
        {
            foreach (ExportEntry trackMove in PackageEditorExperimentsM.GetInterpTrackMovesForInterpData(interpData))
            {
                AddIfShiftable(trackMove);
            }
        }
        else if (activeExport?.FileRef is { } pcc)
        {
            foreach (ExportEntry trackMove in pcc.Exports.Where(PackageEditorExperimentsM.CanShiftInterpTrackMove))
            {
                AddIfShiftable(trackMove);
            }
        }

        return targets;
    }

    internal int ShiftAllInterpTrackMoves(ShiftInterpTrackParameters parameters)
    {
        if (parameters is null)
        {
            return 0;
        }

        IReadOnlyList<ExportEntry> targetTracks = GetAllShiftableTrackMoves();
        if (targetTracks.Count == 0)
        {
            return 0;
        }

        foreach (TrackMovePlaybackOption option in availableTrackMoves)
        {
            if (option.Model is { AutoCommit: false, HasPendingChanges: true })
            {
                option.Model.CommitChanges();
            }
        }
        if (!ActiveModel.AutoCommit && ActiveModel.HasPendingChanges)
        {
            ActiveModel.CommitChanges();
        }

        float selectedTime = SelectedKeyframe?.Time ?? 0f;
        List<ExportEntry> shiftedTracks = PackageEditorExperimentsM.ShiftInterpTrackMoves(targetTracks, parameters);
        if (shiftedTracks.Count == 0)
        {
            SceneStatus = $"Shifted 0 InterpTrackMove track(s); {levelPaths.Count} level backdrop file(s).";
            return 0;
        }

        var shiftedUIndexes = shiftedTracks.Select(track => track.UIndex).ToHashSet();
        foreach (TrackMovePlaybackOption option in availableTrackMoves)
        {
            if (option.TrackMove is not null
                && shiftedUIndexes.Contains(option.TrackMove.UIndex)
                && option.Model is not null
                && !ReferenceEquals(option.Model, ActiveModel))
            {
                option.Model.Load(option.TrackMove);
            }
        }

        foreach (ExportEntry shiftedTrack in shiftedTracks)
        {
            MarkActiveDialoguePackageEdit(shiftedTrack);
        }

        if (isDialogueConversationPreview)
        {
            BuildDialogueRuntimeActorSnapshots();
        }

        if (ActiveTrackMoveExport is { } activeExport && shiftedUIndexes.Contains(activeExport.UIndex))
        {
            ReloadCurrentExport(selectedTime + parameters.TimeOffset);
        }
        else
        {
            trajectorySamplesDirty = true;
            RefreshKeyframePanel();
            SceneViewer.MarkRenderDirty();
        }

        SceneStatus = $"Shifted {shiftedTracks.Count} InterpTrackMove track(s); {levelPaths.Count} level backdrop file(s).";
        return shiftedTracks.Count;
    }

    private void ApplyPosTrackInterpModeToAll_Click(object sender, RoutedEventArgs e)
    {
        StopPlayback();
        if (SelectedKeyframe is not { } keyframe || ActiveModel.Keyframes.Count == 0)
        {
            return;
        }

        ActiveModel.SetAllPosTrackInterpModes(keyframe.PosTrackInterpMode);
        RefreshKeyframePanel();
        trajectorySamplesDirty = true;
        SceneStatus = $"Set PosTrack InterpMode to {keyframe.PosTrackInterpMode} for {ActiveModel.Keyframes.Count} keyframe(s).";
        SceneViewer.MarkRenderDirty();
    }

    private void ApplyEulerTrackInterpModeToAll_Click(object sender, RoutedEventArgs e)
    {
        StopPlayback();
        if (SelectedKeyframe is not { } keyframe || ActiveModel.Keyframes.Count == 0)
        {
            return;
        }

        ActiveModel.SetAllEulerTrackInterpModes(keyframe.EulerTrackInterpMode);
        RefreshKeyframePanel();
        trajectorySamplesDirty = true;
        SceneStatus = $"Set EulerTrack InterpMode to {keyframe.EulerTrackInterpMode} for {ActiveModel.Keyframes.Count} keyframe(s).";
        SceneViewer.MarkRenderDirty();
    }

    private void ReloadCurrentExport(float preferredSelectionTime)
    {
        UnregisterKeyframes();
        ActiveModel.Load(ActiveTrackMoveExport);
        trajectorySamplesDirty = true;
        KeyframeList.ItemsSource = ActiveModel.Keyframes;
        RegisterKeyframes();
        SelectedKeyframe = ActiveModel.Keyframes.Count == 0
            ? null
            : ActiveModel.Keyframes.MinBy(keyframe => MathF.Abs(keyframe.Time - preferredSelectionTime));
        RefreshKeyframePanel();
        SceneViewer.MarkRenderDirty();
    }

    private void KeyframeList_PreviewMouseRightButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(KeyframeList, (DependencyObject)e.OriginalSource) is ListBoxItem { DataContext: CurveEditor3DKeyframe keyframe })
        {
            SelectedKeyframe = keyframe;
        }
    }

    private void ShowKeyframeContextMenu(FrameworkElement placementTarget)
    {
        ContextMenu menu = CreateKeyframeContextMenu();
        menu.PlacementTarget = placementTarget;
        menu.IsOpen = true;
    }

    private void ShowViewportContextMenu(FrameworkElement placementTarget)
    {
        Point viewportPoint = Mouse.GetPosition(SceneViewer);
        pendingViewportKeyframeLocation = GetViewportKeyframeLocation(viewportPoint);
        if (SelectedKeyframe is { } selectedKeyframe)
        {
            pendingViewportSelectedKeyframeLocation = GetViewportKeyframeLocation(viewportPoint, selectedKeyframe.Location);
        }

        var menu = new ContextMenu { PlacementTarget = placementTarget };
        var snapItem = new MenuItem
        {
            Header = "Snap Selected Keyframe Here",
            IsEnabled = SelectedKeyframe is not null
        };
        snapItem.Click += SnapSelectedKeyframeToViewport_Click;
        menu.Items.Add(snapItem);

        var snapActorItem = new MenuItem
        {
            Header = "Snap Selected Actor Here",
            IsEnabled = selectedPreviewActor is not null
        };
        Vector3 actorLocation = selectedPreviewActor is null
            ? default
            : GetViewportKeyframeLocation(viewportPoint, selectedPreviewActor.Origin.Location,
                returnTrackSpace: false);
        snapActorItem.Click += (_, _) =>
        {
            if (selectedPreviewActor is not null)
            {
                SetSelectedPreviewActorOrigin(new CameraOrigin(actorLocation, selectedPreviewActor.Origin.Rotation));
            }
        };
        menu.Items.Add(snapActorItem);
        menu.Items.Add(new Separator());

        var addItem = new MenuItem
        {
            Header = "Add Keyframe",
            IsEnabled = ActiveModel.Keyframes.Count > 0
        };
        addItem.Click += AddKeyframeAfterLast_Click;
        menu.Items.Add(addItem);
        menu.IsOpen = true;
    }

    private Vector3 GetViewportKeyframeLocation(Point viewportPoint, Vector3? depthReference = null,
        bool returnTrackSpace = true)
    {
        CameraOrigin? coordinateBasis = returnTrackSpace ? ActiveTrackCoordinateBasis : null;
        Vector3 ToTrackSpace(Vector3 worldLocation) => coordinateBasis is { } basis
            ? InterpTrackMoveTransform.ToLocal(basis, new CameraOrigin(worldLocation, Vector3.Zero)).Location
            : worldLocation;
        if (depthReference is null && ActiveModel.Keyframes.Count == 0)
        {
            return ToTrackSpace(RenderContext.Camera.Position + RenderContext.Camera.CameraForward * 100f);
        }

        Vector3 referenceLocation = depthReference ?? ActiveModel.Keyframes[^1].Location;
        if (coordinateBasis is { } activeBasis)
        {
            referenceLocation = InterpTrackMoveTransform.ToWorld(activeBasis,
                new CameraOrigin(referenceLocation, Vector3.Zero)).Location;
        }
        Vector2 normalizedViewportPoint = RenderContext.PixelToViewportNormalized(
            (float)viewportPoint.X, (float)viewportPoint.Y);
        float normalizedX = normalizedViewportPoint.X;
        float normalizedY = normalizedViewportPoint.Y;
        Vector3 forward = RenderContext.Camera.CameraForward;
        Vector3 right = RenderContext.Camera.CameraRight;
        Vector3 up = RenderContext.Camera.CameraUp;
        Vector3 cameraPosition = RenderContext.Camera.Position;

        if (RenderContext.Camera.IsOrthographic)
        {
            return ToTrackSpace(cameraPosition
                                + (right * (normalizedX * RenderContext.Camera.OrthoWidth * 0.5f))
                                + (up * (normalizedY * RenderContext.Camera.OrthoWidth / MathF.Max(RenderContext.Camera.aspect, float.Epsilon) * 0.5f))
                                + (forward * Vector3.Dot(referenceLocation - cameraPosition, forward)));
        }

        float halfHeightAtUnitDepth = MathF.Tan(RenderContext.Camera.FOV * 0.5f);
        Vector3 rayDirection = Vector3.Normalize(forward + right * normalizedX * halfHeightAtUnitDepth * RenderContext.Camera.aspect + up * normalizedY * halfHeightAtUnitDepth);
        float denominator = Vector3.Dot(rayDirection, forward);
        if (MathF.Abs(denominator) < 0.0001f)
        {
            return ToTrackSpace(referenceLocation);
        }

        float distance = Vector3.Dot(referenceLocation - cameraPosition, forward) / denominator;
        if (distance <= 0f || float.IsNaN(distance) || float.IsInfinity(distance))
        {
            return ToTrackSpace(referenceLocation);
        }

        return ToTrackSpace(cameraPosition + rayDirection * distance);
    }

    private void RefreshKeyframePanel()
    {
        KeyframeList?.Items.Refresh();
        OnPropertyChanged(nameof(SelectedKeyframe));
        KeyframeList.SelectedItem = SelectedKeyframe;
        if (SelectedKeyframe is not null)
        {
            KeyframeList.ScrollIntoView(SelectedKeyframe);
        }
    }

    private void RefreshFovKeyframePanel()
    {
        FovKeyframeList?.Items.Refresh();
        OnPropertyChanged(nameof(SelectedFovKeyframe));
        FovKeyframeList.SelectedItem = SelectedFovKeyframe;
        if (SelectedFovKeyframe is not null)
        {
            FovKeyframeList.ScrollIntoView(SelectedFovKeyframe);
        }
    }

    private void SnapCameraToKey_Click(object sender, RoutedEventArgs e)
    {
        StopPlayback();
        if (SelectedKeyframe is not { } keyframe)
        {
            return;
        }

        SnapCameraToKey(keyframe);
    }

    private void SnapCameraToKey(CurveEditor3DKeyframe keyframe, bool focusViewport = true)
    {
        if (CameraFramingMode)
        {
            PreviewSelectedCameraTrackValue();
            SceneViewer.MarkRenderDirty();
            if (focusViewport)
            {
                SceneViewer.Focus();
            }
            return;
        }

        const float degreesToRadians = 0.017453292519943295f;
        const float cameraDistance = 150f;
        CameraOrigin displayOrigin = keyframe.DisplayOrigin;
        RenderContext.Camera.Roll = displayOrigin.Rotation.X * degreesToRadians;
        RenderContext.Camera.Pitch = displayOrigin.Rotation.Y * degreesToRadians;
        RenderContext.Camera.Yaw = displayOrigin.Rotation.Z * degreesToRadians;
        RenderContext.Camera.Position = displayOrigin.Location - RenderContext.Camera.CameraForward * cameraDistance;
        RenderContext.Camera.FocusDepth = 0f;
        UpdateCameraPositionText();
        UpdateCameraRotationText();
        SceneViewer.MarkRenderDirty();
        if (focusViewport)
        {
            SceneViewer.Focus();
        }
    }

    private void PlayMoveButton_Loaded(object sender, RoutedEventArgs e)
    {
        playMoveButton = (Button)sender;
        UpdatePlaybackButton();
    }

    private void PlayActorButton_Loaded(object sender, RoutedEventArgs e)
    {
        playActorButton = (Button)sender;
        UpdatePlaybackButton();
    }

    private void PlayMove_Click(object sender, RoutedEventArgs e)
    {
        suppressTrackVisualizationForCameraPreview = false;
        if (isPlayingMove)
        {
            bool wasPlayingCamera = !isPlayingActor;
            StopPlayback();
            if (wasPlayingCamera)
            {
                return;
            }
        }

        if (ActiveModel.Keyframes.Count == 0)
        {
            return;
        }

        SetPlaybackRangeForCurrentMode();
        if (playbackEndTime <= playbackStartTime)
        {
            ApplyCameraAtTime(playbackStartTime);
            return;
        }

        if (playMoveButton is not null)
        {
            playMoveButton.Content = "Stop";
        }
        RenderContext.TransformWidget.Attach = null;
        playbackElapsed = 0f;
        playbackCurrentTime = playbackStartTime;
        isPlayingActor = false;
        playbackActors.Clear();
        isPlayingMove = true;
        lastPlaybackUiRefreshTimestamp = 0;
        RenderContext.ForceContinuousRendering = true;
        ApplyCameraAtTime(playbackStartTime);
        SceneViewer.Focus();
    }

    private void PlayActor_Click(object sender, RoutedEventArgs e)
    {
        suppressTrackVisualizationForCameraPreview = false;
        if (isPlayingMove)
        {
            bool wasPlayingActor = isPlayingActor;
            StopPlayback();
            if (wasPlayingActor)
            {
                return;
            }
        }

        playbackActors.Clear();
        foreach (PreviewActorConfiguration actor in previewActors)
        {
            previewActorTrackAssignments.TryGetValue(actor, out TrackMovePlaybackOption trackMove);
            if (dialogueNodePreview is null && trackMove?.Model?.Keyframes is not { Count: > 0 })
            {
                continue;
            }

            CameraOrigin originalOrigin = actor.Origin;
            playbackActors.Add(new PreviewActorPlaybackState
            {
                Actor = actor,
                TrackMove = trackMove,
                OriginalOrigin = originalOrigin,
                MoveFrame = GetTrackMoveFrame(trackMove)
            });
        }

        if (playbackActors.Count == 0)
        {
            return;
        }

        foreach (PreviewActorPlaybackState state in playbackActors)
        {
            ApplyAssignedGestureToActor(state.Actor);
        }

        SetPlaybackRangeForCurrentMode(includeActorTracks: true);
        if (playbackEndTime <= playbackStartTime)
        {
            ApplyActorsAtTime(playbackStartTime);
            RestorePlaybackActorOrigins();
            playbackActors.Clear();
            return;
        }

        if (playActorButton is not null)
        {
            playActorButton.Content = "Stop Actors";
        }
        RenderContext.TransformWidget.Attach = null;
        playbackElapsed = 0f;
        playbackCurrentTime = playbackStartTime;
        isPlayingActor = true;
        isPlayingMove = true;
        lastPlaybackUiRefreshTimestamp = 0;
        RenderContext.ForceContinuousRendering = true;
        ApplyActorsAtTime(playbackStartTime);
        dialoguePreviewAudioStarted = false;
        faceOnlyVoAudioStarted = false;
        if (activeFaceOnlyVoEvent is not null)
        {
            EndActiveFaceOnlyVo();
        }
        if (faceOnlyVoEvents.Count > 0)
        {
            ApplyFaceOnlyVoAtTime(playbackStartTime);
        }
        UpdateDialoguePreviewAudio(playbackStartTime);
        SceneViewer.Focus();
    }

    private void UpdatePlayback(object sender, float deltaTime)
    {
        float scaledDelta = deltaTime * playbackSpeed;
        if (isPlayingDialogueTimeline)
        {
            float endTime = GetDialogueTimelineEndTime();
            float nextTime = MathF.Min(dialogueTimelineCurrentTime + scaledDelta, endTime);
            ApplyDialogueTimelineAtTime(nextTime, reconstruct: false);
            if (nextTime >= endTime)
            {
                PauseDialogueTimeline();
            }
            return;
        }

        if (!isPlayingMove)
        {
            return;
        }

        playbackElapsed += scaledDelta;
        float time = playbackStartTime + playbackElapsed;
        if (time >= playbackEndTime)
        {
            ApplyPlaybackAtTime(playbackEndTime);
            StopPlayback();
            return;
        }

        ApplyPlaybackAtTime(time);
    }

    private void DialogueTimelinePlayPause_Click(object sender, RoutedEventArgs e)
    {
        if (isPlayingDialogueTimeline)
        {
            PauseDialogueTimeline();
            return;
        }

        float endTime = GetDialogueTimelineEndTime();
        if (endTime <= 0 || dialogueTimelineCurrentTime >= endTime
                         && (dialogueBranchOptions.Count > 0
                             || GetPendingDialogueSceneShopSegment() is not null))
        {
            return;
        }
        if (dialogueTimelineCurrentTime >= endTime)
        {
            StartDialogueTimelinePlaybackAt(0, reconstruct: true);
            return;
        }

        StartDialogueTimelinePlayback();
    }

    private void StartDialogueTimelinePlayback(bool applyCurrentFrame = true)
    {
        if (isPlayingMove)
        {
            StopPlayback(false);
        }
        suppressTrackVisualizationForCameraPreview = false;
        isPlayingDialogueTimeline = true;
        lastPlaybackUiRefreshTimestamp = 0;
        lastDialogueTimelineUiRefreshTimestamp = 0;
        if (FindName("DialogueTimelinePlayButton") is Button playButton)
        {
            playButton.Content = "Pause";
        }
        RenderContext.ForceContinuousRendering = true;
        if (applyCurrentFrame && activeDialogueTimelineSegment is not null)
        {
            ApplyPlaybackAtTime(Math.Clamp(dialogueTimelineCurrentTime - activeDialogueTimelineSegment.StartTime,
                0, activeDialogueTimelineSegment.Duration), playAudio: true);
        }
        SceneViewer?.MarkRenderDirty();
        SceneViewer.Focus();
    }

    private void StartDialogueTimelinePlaybackAt(float globalTime, bool reconstruct)
    {
        // Enter the playing state before restoring/evaluating the target node. This makes the
        // first evaluation start body animation, FaceFX and VO together instead of producing a
        // paused frame whose audio-start flags have to be repaired by a second Play click.
        StartDialogueTimelinePlayback(applyCurrentFrame: false);
        ApplyDialogueTimelineAtTime(globalTime, reconstruct);
    }

    private void DialogueTimelineRewind_Click(object sender, RoutedEventArgs e)
    {
        DialogueTimelineSegment node = activeDialogueTimelineSegment
                                       ?? dialogueTimelineActivePath.FirstOrDefault(segment =>
                                           dialogueTimelineCurrentTime >= segment.StartTime
                                           && dialogueTimelineCurrentTime <= segment.EndTime)
                                       ?? dialogueTimelineActivePath.FirstOrDefault();
        if (node is null)
        {
            return;
        }
        PauseDialogueTimeline();
        ClearDialogueSceneShopSelectionsFrom(node);
        ForceCachedDialogueSegmentReactivation(node);
        StartDialogueTimelinePlaybackAt(node.StartTime, reconstruct: true);
    }

    public void HandleUpdate(List<PackageUpdate> updates)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => HandleUpdate(updates));
            return;
        }
        if (!isDialogueConversationPreview || dialoguePreviewWorkingPackage is null
                                            || applyingDialogueWorkingMemoryHistory
                                            || suppressDialoguePackageEditTracking
                                            || !HasDialogueWorkingPackageChanges())
        {
            return;
        }

        foreach (PackageUpdate update in updates)
        {
            bool markedNode = false;
            if (dialoguePreviewWorkingPackage.TryGetUExport(update.Index, out ExportEntry changedExport))
            {
                foreach (DialogueTimelineSegment segment in dialogueTimelineSegments)
                {
                    bool belongsToNode = GetDialogueNodeInterpDatas(segment.Node).Any(interpData =>
                        changedExport == interpData || changedExport.IsDescendantOf(interpData));
                    if (!belongsToNode)
                    {
                        continue;
                    }

                    MarkDialogueWorkingPackageNodeDirty(segment, changedExport.UIndex);
                    markedNode = true;
                }
            }

            if (!markedNode && activeDialogueTimelineSegment is not null)
            {
                MarkDialogueWorkingPackageNodeDirty(activeDialogueTimelineSegment, changedExport?.UIndex);
            }
        }
        QueueDialoguePackageEditorScopeRefresh();
        DialoguePackageEditorTab.Header = "Package Editor *";
        PauseDialogueTimeline();
        UpdateDialogueNodeCommitButton();
        dialogueWorkingMemoryPackageRevision = ++dialogueWorkingMemoryNextPackageRevision;
        ScheduleDialogueWorkingMemoryCapture();
    }

    private void MarkDialogueWorkingPackageNodeDirty(DialogueTimelineSegment segment, int? changedExportIndex)
    {
        if (segment is null)
        {
            return;
        }

        if (!pendingDialogueWorkingPackageNodeRefreshes.TryGetValue(segment, out HashSet<int> changedExportIndexes))
        {
            changedExportIndexes = [];
            pendingDialogueWorkingPackageNodeRefreshes[segment] = changedExportIndexes;
        }
        if (changedExportIndex is > 0)
        {
            changedExportIndexes.Add(changedExportIndex.Value);
        }

        if (dialogueSceneShopRuntimeCache.TryGetValue(segment,
                out Dictionary<string, DialogueSegmentRuntime> variants))
        {
            foreach (DialogueSegmentRuntime runtime in variants.Values)
            {
                runtime.HasPendingPackageChanges = true;
            }
        }
        if (dialogueRuntimeCache.TryGetValue(segment, out DialogueSegmentRuntime selectedRuntime))
        {
            selectedRuntime.HasPendingPackageChanges = true;
        }
    }

    private static DialogueRuntimeEditState CaptureDialogueRuntimeEditState(DialogueSegmentRuntime runtime) =>
        new(
            runtime.HasPendingPreviewChanges,
            runtime.HasPendingPackageChanges,
            runtime.TrackMoves.Any(option => option.Model?.HasPendingChanges == true
                                             || option.FovModel?.HasPendingChanges == true),
            runtime.ActorOriginOverrides.ToDictionary(),
            runtime.ActorTrackAssignments.ToDictionary(pair => pair.Key,
                pair => (pair.Value.TrackMove.UIndex, pair.Value.Group?.UIndex ?? 0),
                StringComparer.OrdinalIgnoreCase),
            runtime.ActorGestureAssignments.ToDictionary(pair => pair.Key,
                pair => (pair.Value.Track.UIndex, pair.Value.Group?.UIndex ?? 0),
                StringComparer.OrdinalIgnoreCase));

    private static void RestoreDialogueRuntimeEditState(DialogueSegmentRuntime runtime,
        DialogueRuntimeEditState state, IReadOnlySet<int> changedExportIndexes)
    {
        runtime.HasPendingPreviewChanges = state.HasPendingPreviewChanges;
        runtime.HasPendingPackageChanges = state.HasPendingPackageChanges || state.HadPendingCurveChanges;
        foreach ((string actorTag, CameraOrigin origin) in state.ActorOriginOverrides)
        {
            runtime.ActorOriginOverrides[actorTag] = origin;
        }

        foreach ((string actorTag, (int trackUIndex, int groupUIndex)) in state.ActorTrackAssignments)
        {
            if (changedExportIndexes.Contains(trackUIndex)
                || groupUIndex != 0 && changedExportIndexes.Contains(groupUIndex))
            {
                continue;
            }
            TrackMovePlaybackOption assignment = runtime.TrackMoves.FirstOrDefault(option =>
                option.TrackMove?.UIndex == trackUIndex && (groupUIndex == 0 || option.Group?.UIndex == groupUIndex));
            if (assignment is not null)
            {
                runtime.ActorTrackAssignments[actorTag] = assignment;
            }
        }
        foreach ((string actorTag, (int trackUIndex, int groupUIndex)) in state.ActorGestureAssignments)
        {
            if (changedExportIndexes.Contains(trackUIndex)
                || groupUIndex != 0 && changedExportIndexes.Contains(groupUIndex))
            {
                continue;
            }
            GestureTrackOption assignment = runtime.GestureTracks.FirstOrDefault(option =>
                option.Track?.UIndex == trackUIndex && (groupUIndex == 0 || option.Group?.UIndex == groupUIndex));
            if (assignment is not null)
            {
                runtime.ActorGestureAssignments[actorTag] = assignment;
            }
        }
    }

    private void RefreshDialogueWorkingPackageNodeRuntimeIfNeeded(DialogueTimelineSegment segment)
    {
        if (segment is null
            || refreshingDialogueWorkingPackageNodeRuntime
            || buildingDialogueRuntimeCache
            || dialoguePreviewWorkingPackage is null
            || !pendingDialogueWorkingPackageNodeRefreshes.TryGetValue(segment,
                out HashSet<int> pendingChangedExportIndexes)
            || !dialogueSceneShopRuntimeCache.TryGetValue(segment,
                out Dictionary<string, DialogueSegmentRuntime> oldVariants)
            || oldVariants.Count == 0)
        {
            return;
        }

        refreshingDialogueWorkingPackageNodeRuntime = true;
        var changedExportIndexes = new HashSet<int>(pendingChangedExportIndexes);
        Dictionary<string, DialogueRuntimeEditState> editStates = oldVariants.ToDictionary(
            pair => pair.Key, pair => CaptureDialogueRuntimeEditState(pair.Value), StringComparer.Ordinal);
        Dictionary<DialogueSceneShopSelectionKey, int> originalSceneShopSelections =
            dialogueSceneShopSelections.ToDictionary();
        bool previousPackageEditSuppression = suppressDialoguePackageEditTracking;
        bool previousCacheEditSuppression = suppressDialogueCacheEditTracking;
        bool previousTimelineLoading = loadingDialogueTimelineSegment;
        try
        {
            suppressDialoguePackageEditTracking = true;
            suppressDialogueCacheEditTracking = true;
            loadingDialogueTimelineSegment = true;

            // Curve controls keep their edits in their node runtime until commit. Before replacing just this
            // node, materialize those edits into the isolated working package so the rewind retains them.
            foreach (CurveEditor3DModel trackModel in oldVariants.Values
                         .SelectMany(runtime => runtime.TrackMoves).Select(option => option.Model)
                         .Where(model => model?.HasPendingChanges == true).Distinct())
            {
                if (!changedExportIndexes.Contains(trackModel.Export.UIndex))
                {
                    trackModel.CommitChanges();
                }
            }
            foreach (CurveEditor3DFovModel fovModel in oldVariants.Values
                         .SelectMany(runtime => runtime.TrackMoves).Select(option => option.FovModel)
                         .Where(model => model?.HasPendingChanges == true).Distinct())
            {
                if (!changedExportIndexes.Contains(fovModel.Export.UIndex))
                {
                    fovModel.CommitChanges();
                }
            }

            dialogueResolvedExportCache.Clear();
            IReadOnlyList<Dictionary<int, int>> selectionVariants = oldVariants.Keys
                .Select(ParseDialogueSceneShopRuntimeKey).ToArray();
            var refreshedVariants = new Dictionary<string, DialogueSegmentRuntime>(StringComparer.Ordinal);
            foreach (Dictionary<int, int> selectionVariant in selectionVariants)
            {
                if (dialogueSceneShopChoicesBySegment.TryGetValue(segment,
                        out IReadOnlyList<DialogueSceneShopChoice> choices))
                {
                    foreach (DialogueSceneShopChoice choice in choices)
                    {
                        dialogueSceneShopSelections.Remove(
                            GetDialogueSceneShopSelectionKey(segment, choice.InterpData));
                    }
                }
                foreach ((int interpDataUIndex, int sceneGroupUIndex) in selectionVariant)
                {
                    dialogueSceneShopSelections[new DialogueSceneShopSelectionKey(segment.Reference,
                        interpDataUIndex)] = sceneGroupUIndex;
                }

                string runtimeKey = GetDialogueSceneShopRuntimeKey(selectionVariant);
                DialogueSegmentRuntime refreshedRuntime = BuildDialogueSegmentRuntime(segment);
                if (editStates.TryGetValue(runtimeKey, out DialogueRuntimeEditState editState))
                {
                    RestoreDialogueRuntimeEditState(refreshedRuntime, editState, changedExportIndexes);
                }
                refreshedVariants[runtimeKey] = refreshedRuntime;
            }

            dialogueSceneShopRuntimeCache[segment] = refreshedVariants;
            string selectedKey = GetDialogueSceneShopRuntimeKey(segment, originalSceneShopSelections);
            dialogueRuntimeCache[segment] = selectedKey is not null
                                             && refreshedVariants.TryGetValue(selectedKey,
                                                 out DialogueSegmentRuntime selectedRuntime)
                ? selectedRuntime
                : refreshedVariants.Values.First();
            MarkDialogueWorkingMemoryDerivedSnapshotsDirty(
                new HashSet<DialogueNodeReference> { segment.Reference });
            pendingDialogueWorkingPackageNodeRefreshes.Remove(segment);
            if (ReferenceEquals(activeDialogueTimelineSegment, segment))
            {
                activeDialogueTimelineSegment = null;
                activeDialogueSegmentRuntime = null;
            }
            SceneStatus = $"Reloaded {segment.NodeLabel} from Package Editor working memory.";
        }
        catch (Exception exception)
        {
            SceneStatus = $"Unable to reload {segment.NodeLabel} from Package Editor working memory: {exception.Message}";
        }
        finally
        {
            dialogueSceneShopSelections.Clear();
            foreach ((DialogueSceneShopSelectionKey selectionKey, int sceneGroupUIndex) in originalSceneShopSelections)
            {
                dialogueSceneShopSelections[selectionKey] = sceneGroupUIndex;
            }
            loadingDialogueTimelineSegment = previousTimelineLoading;
            suppressDialogueCacheEditTracking = previousCacheEditSuppression;
            suppressDialoguePackageEditTracking = previousPackageEditSuppression;
            refreshingDialogueWorkingPackageNodeRuntime = false;
            UpdateDialogueNodeCommitButton();
        }
    }

    private bool EnsureDialogueRuntimeCached(DialogueTimelineSegment segment)
    {
        if (!isDialogueConversationPreview || segment is null)
        {
            return false;
        }

        var path = new Stack<DialogueTimelineSegment>();
        for (DialogueTimelineSegment current = segment; current is not null; current = current.Parent)
        {
            path.Push(current);
        }
        DialogueTimelineSegment[] orderedPath = path.ToArray();
        int firstRefreshIndex = Array.FindIndex(orderedPath,
            pendingDialogueWorkingMemoryDerivedRefreshes.Contains);
        for (int index = 0; index < orderedPath.Length; index++)
        {
            DialogueTimelineSegment pathSegment = orderedPath[index];
            if (dialogueRuntimeCache.ContainsKey(pathSegment))
            {
                continue;
            }
            if (!BuildDialogueRuntimeCacheForSegment(pathSegment))
            {
                return false;
            }
            if (firstRefreshIndex < 0 || index < firstRefreshIndex)
            {
                firstRefreshIndex = index;
            }
        }

        if (firstRefreshIndex >= 0)
        {
            DialogueTimelineSegment[] refreshPath = orderedPath[firstRefreshIndex..];
            BuildDialogueRuntimeActorSnapshots(refreshPath);
            pendingDialogueWorkingMemoryDerivedRefreshes.ExceptWith(refreshPath);
        }
        return dialogueRuntimeCache.ContainsKey(segment);
    }

    private bool BuildDialogueRuntimeCacheForSegment(DialogueTimelineSegment segment)
    {
        Dictionary<DialogueSceneShopSelectionKey, int> originalSceneShopSelections =
            dialogueSceneShopSelections.ToDictionary();
        bool previousPackageEditSuppression = suppressDialoguePackageEditTracking;
        bool previousCacheEditSuppression = suppressDialogueCacheEditTracking;
        bool previousTimelineLoading = loadingDialogueTimelineSegment;
        try
        {
            suppressDialoguePackageEditTracking = true;
            suppressDialogueCacheEditTracking = true;
            loadingDialogueTimelineSegment = true;

            // Lazily construct ONLY the active SceneShop selection for this segment on demand
            // (other SceneShop variants are built lazily if/when the user selects them).
            string selectedKey = GetDialogueSceneShopRuntimeKey(segment, originalSceneShopSelections);
            Dictionary<int, int> activeVariant = selectedKey is not null
                ? ParseDialogueSceneShopRuntimeKey(selectedKey)
                : GetDialogueSceneShopSelectionVariants(segment).FirstOrDefault() ?? new Dictionary<int, int>();

            if (dialogueSceneShopChoicesBySegment.TryGetValue(segment,
                    out IReadOnlyList<DialogueSceneShopChoice> choices))
            {
                foreach (DialogueSceneShopChoice choice in choices)
                {
                    dialogueSceneShopSelections.Remove(
                        GetDialogueSceneShopSelectionKey(segment, choice.InterpData));
                }
            }
            foreach ((int interpDataUIndex, int sceneGroupUIndex) in activeVariant)
            {
                dialogueSceneShopSelections[new DialogueSceneShopSelectionKey(segment.Reference,
                    interpDataUIndex)] = sceneGroupUIndex;
            }

            string runtimeKey = GetDialogueSceneShopRuntimeKey(activeVariant);
            DialogueSegmentRuntime runtime = BuildDialogueSegmentRuntime(segment);
            if (deferredDialogueWorkingMemoryRuntimeSnapshots is not null
                && deferredDialogueWorkingMemoryRuntimeSnapshots.TryGetValue(
                    new DialogueWorkingMemoryRuntimeKey(segment.Reference, runtimeKey),
                    out DialogueWorkingMemoryRuntimeSnapshot state))
            {
                ApplyDialogueWorkingMemoryRuntimeSnapshot(runtime, state);
            }

            if (!dialogueSceneShopRuntimeCache.TryGetValue(segment,
                    out Dictionary<string, DialogueSegmentRuntime> runtimeVariants))
            {
                runtimeVariants = new Dictionary<string, DialogueSegmentRuntime>(StringComparer.Ordinal);
                dialogueSceneShopRuntimeCache[segment] = runtimeVariants;
            }
            runtimeVariants[runtimeKey] = runtime;
            dialogueRuntimeCache[segment] = runtime;
            pendingDialogueWorkingPackageNodeRefreshes.Remove(segment);
            return true;
        }
        catch (Exception exception)
        {
            SceneStatus = $"Unable to load {segment.NodeLabel} from working memory: {exception.Message}";
            return false;
        }
        finally
        {
            dialogueSceneShopSelections.Clear();
            foreach ((DialogueSceneShopSelectionKey selectionKey, int sceneGroupUIndex) in
                     originalSceneShopSelections)
            {
                dialogueSceneShopSelections[selectionKey] = sceneGroupUIndex;
            }
            loadingDialogueTimelineSegment = previousTimelineLoading;
            suppressDialogueCacheEditTracking = previousCacheEditSuppression;
            suppressDialoguePackageEditTracking = previousPackageEditSuppression;
        }
    }

    private bool HasDialogueWorkingPackageChanges()
    {
        if (dialoguePreviewWorkingPackage is null || dialoguePreviewSourcePackage is null)
        {
            return false;
        }

        return dialoguePreviewWorkingPackage.Names.Count != dialoguePreviewSourcePackage.Names.Count
               || !dialoguePreviewWorkingPackage.Names.SequenceEqual(dialoguePreviewSourcePackage.Names)
               || dialoguePreviewWorkingPackage.Imports.Count != dialogueWorkingCommittedImportCount
               || dialoguePreviewWorkingPackage.Exports.Count != dialogueWorkingCommittedExportCount
               || dialoguePreviewWorkingPackage.Imports.Any(entry => entry.EntryHasPendingChanges)
               || dialoguePreviewWorkingPackage.Exports.Any(entry => entry.EntryHasPendingChanges);
    }

    private IEnumerable<DialogueSegmentRuntime> GetAllCachedDialogueRuntimes() =>
        dialogueSceneShopRuntimeCache.Values.SelectMany(variants => variants.Values)
            .Concat(dialogueRuntimeCache.Values)
            .Distinct();

    private bool CommitDialogueWorkingPackageChanges(out int changedEntryCount, out string error)
    {
        changedEntryCount = 0;
        error = null;
        if (dialoguePreviewWorkingPackage is null || dialoguePreviewSourcePackage is null
                                                        || !HasDialogueWorkingPackageChanges())
        {
            return true;
        }

        IMEPackage working = dialoguePreviewWorkingPackage;
        IMEPackage source = dialoguePreviewSourcePackage;
        if (source.Names.Count != dialogueWorkingCommittedNameCount
            || source.Imports.Count != dialogueWorkingCommittedImportCount
            || source.Exports.Count != dialogueWorkingCommittedExportCount)
        {
            error = "The source package structure changed outside the preview. Close and reopen the preview before committing its package edits.";
            return false;
        }
        if (working.Names.Count < dialogueWorkingCommittedNameCount
            || working.Imports.Count < dialogueWorkingCommittedImportCount
            || working.Exports.Count < dialogueWorkingCommittedExportCount)
        {
            error = "The preview package removed table entries in a way that cannot be merged into the open source package.";
            return false;
        }

        suppressDialoguePackageEditTracking = true;
        try
        {
            for (int index = 0; index < dialogueWorkingCommittedNameCount; index++)
            {
                if (!string.Equals(source.Names[index], working.Names[index], StringComparison.Ordinal))
                {
                    source.replaceName(index, working.Names[index]);
                }
            }
            for (int index = dialogueWorkingCommittedNameCount; index < working.Names.Count; index++)
            {
                int sourceIndex = source.FindNameOrAdd(working.Names[index]);
                if (sourceIndex != index)
                {
                    error = $"Unable to preserve name index {index} while merging the preview package.";
                    return false;
                }
            }

            for (int index = dialogueWorkingCommittedImportCount; index < working.Imports.Count; index++)
            {
                ImportEntry workingImport = working.Imports[index];
                var sourceImport = new ImportEntry(source) { Header = workingImport.Header };
                source.AddImport(sourceImport);
                if (sourceImport.UIndex != workingImport.UIndex)
                {
                    error = $"Unable to preserve import index {workingImport.UIndex} while merging the preview package.";
                    return false;
                }
                changedEntryCount++;
            }
            for (int index = dialogueWorkingCommittedExportCount; index < working.Exports.Count; index++)
            {
                ExportEntry workingExport = working.Exports[index];
                var sourceExport = new ExportEntry(source, workingExport.Header) { Data = workingExport.Data };
                source.AddExport(sourceExport);
                if (sourceExport.UIndex != workingExport.UIndex)
                {
                    error = $"Unable to preserve export index {workingExport.UIndex} while merging the preview package.";
                    return false;
                }
                changedEntryCount++;
            }

            for (int index = 0; index < dialogueWorkingCommittedImportCount; index++)
            {
                ImportEntry workingImport = working.Imports[index];
                if (!workingImport.EntryHasPendingChanges)
                {
                    continue;
                }
                source.Imports[index].Header = workingImport.Header;
                changedEntryCount++;
            }
            for (int index = 0; index < dialogueWorkingCommittedExportCount; index++)
            {
                ExportEntry workingExport = working.Exports[index];
                if (!workingExport.EntryHasPendingChanges)
                {
                    continue;
                }
                ExportEntry sourceExport = source.Exports[index];
                sourceExport.Header = workingExport.Header;
                sourceExport.Data = workingExport.Data;
                changedEntryCount++;
            }

            dialogueWorkingCommittedNameCount = working.Names.Count;
            dialogueWorkingCommittedImportCount = working.Imports.Count;
            dialogueWorkingCommittedExportCount = working.Exports.Count;
            foreach (ImportEntry import in working.Imports)
            {
                import.HeaderChanged = false;
                import.EntryHasPendingChanges = false;
            }
            foreach (ExportEntry export in working.Exports)
            {
                export.DataChanged = false;
                export.HeaderChanged = false;
                export.EntryHasPendingChanges = false;
            }
            foreach (DialogueSegmentRuntime runtime in GetAllCachedDialogueRuntimes())
            {
                runtime.HasPendingPackageChanges = false;
            }
            DialoguePackageEditorTab.Header = "Package Editor";
            return true;
        }
        catch (Exception exception)
        {
            error = exception.Message;
            return false;
        }
        finally
        {
            suppressDialoguePackageEditTracking = false;
        }
    }

    private bool SaveDialogueSourcePackageIfModified(out bool packageSaved, out string error)
    {
        packageSaved = false;
        error = null;
        if (dialoguePreviewSourcePackage is not { IsModified: true } sourcePackage)
        {
            return true;
        }

        try
        {
            if (!sourcePackage.SaveWithMountWarning(Window.GetWindow(this)))
            {
                return false;
            }
            packageSaved = true;
            return true;
        }
        catch (Exception exception)
        {
            error = exception.Message;
            return false;
        }
    }

    private void DialogueNodeCommit_Click(object sender, RoutedEventArgs e)
    {
        if (!isDialogueConversationPreview || activeDialogueSegmentRuntime is null)
        {
            return;
        }

        foreach (CurveEditor3DModel trackModel in activeDialogueSegmentRuntime.TrackMoves
                     .Select(option => option.Model).Where(model => model is not null).Distinct())
        {
            trackModel.CommitChanges();
        }
        foreach (CurveEditor3DFovModel fovModel in activeDialogueSegmentRuntime.TrackMoves
                     .Select(option => option.FovModel).Where(model => model is not null).Distinct())
        {
            fovModel.CommitChanges();
        }
        if (!CommitDialogueWorkingPackageChanges(out int changedEntryCount, out string error))
        {
            activeDialogueSegmentRuntime.HasPendingPackageChanges = true;
            MessageBox.Show(Window.GetWindow(this), $"Unable to commit the cached package edits: {error}",
                "Commit Dialogue Node", MessageBoxButton.OK, MessageBoxImage.Error);
            UpdateDialogueNodeCommitButton();
            return;
        }
        if (!SaveDialogueSourcePackageIfModified(out bool packageSaved, out error))
        {
            activeDialogueSegmentRuntime.HasPendingPackageChanges = true;
            if (error != null)
                MessageBox.Show(Window.GetWindow(this), $"The cache was committed in memory, but the package could not be saved: {error}",
                    "Commit Dialogue Node", MessageBoxButton.OK, MessageBoxImage.Error);
            UpdateDialogueNodeCommitButton();
            return;
        }
        activeDialogueSegmentRuntime.HasPendingPreviewChanges = false;
        activeDialogueSegmentRuntime.HasPendingPackageChanges = false;
        UpdateDialogueNodeCommitButton();
        ResetDialogueWorkingMemoryHistory();
        string saveStatus = packageSaved ? " The PCC was saved." : string.Empty;
        SceneStatus = (changedEntryCount > 0
            ? $"Committed cached edits for {activeDialogueSegmentRuntime.Segment.NodeLabel}, including {changedEntryCount} package entr{(changedEntryCount == 1 ? "y" : "ies")}."
            : $"Committed cached edits for {activeDialogueSegmentRuntime.Segment.NodeLabel}.") + saveStatus;
    }

    private void DialogueCacheCommitAll_Click(object sender, RoutedEventArgs e)
    {
        if (!isDialogueConversationPreview || dialogueRuntimeCache.Count == 0)
        {
            return;
        }

        DialogueSegmentRuntime[] pendingRuntimes = GetAllCachedDialogueRuntimes()
            .Where(runtime => runtime.HasPendingChanges).ToArray();
        if (pendingRuntimes.Length == 0)
        {
            return;
        }
        if (MessageBox.Show(Window.GetWindow(this),
                $"Commit all cached TrackMove, FOV, and Package Editor edits from {pendingRuntimes.Length} node(s) to "
                + $"{Path.GetFileName(dialogueNodePreview.Conversation.Export.FileRef.FilePath)}?",
                "Commit Entire Dialogue Cache", MessageBoxButton.YesNo, MessageBoxImage.Warning)
            != MessageBoxResult.Yes)
        {
            return;
        }

        foreach (CurveEditor3DModel trackModel in pendingRuntimes.SelectMany(runtime => runtime.TrackMoves)
                     .Select(option => option.Model).Where(model => model is not null).Distinct())
        {
            trackModel.CommitChanges();
        }
        foreach (CurveEditor3DFovModel fovModel in pendingRuntimes.SelectMany(runtime => runtime.TrackMoves)
                     .Select(option => option.FovModel).Where(model => model is not null).Distinct())
        {
            fovModel.CommitChanges();
        }
        if (!CommitDialogueWorkingPackageChanges(out int changedEntryCount, out string error))
        {
            foreach (DialogueSegmentRuntime runtime in pendingRuntimes)
            {
                runtime.HasPendingPackageChanges = true;
            }
            MessageBox.Show(Window.GetWindow(this), $"Unable to commit the cached package edits: {error}",
                "Commit Entire Dialogue Cache", MessageBoxButton.OK, MessageBoxImage.Error);
            UpdateDialogueNodeCommitButton();
            return;
        }
        if (!SaveDialogueSourcePackageIfModified(out bool packageSaved, out error))
        {
            foreach (DialogueSegmentRuntime runtime in pendingRuntimes)
            {
                runtime.HasPendingPackageChanges = true;
            }
            if (error != null)
                MessageBox.Show(Window.GetWindow(this), $"The cache was committed in memory, but the package could not be saved: {error}",
                    "Commit Entire Dialogue Cache", MessageBoxButton.OK, MessageBoxImage.Error);
            UpdateDialogueNodeCommitButton();
            return;
        }
        foreach (DialogueSegmentRuntime runtime in pendingRuntimes)
        {
            runtime.HasPendingPreviewChanges = false;
            runtime.HasPendingPackageChanges = false;
        }
        UpdateDialogueNodeCommitButton();
        ResetDialogueWorkingMemoryHistory();
        string saveStatus = packageSaved ? " The PCC was saved." : string.Empty;
        SceneStatus = (changedEntryCount > 0
            ? $"Committed the entire dialogue cache ({pendingRuntimes.Length} changed node(s), {changedEntryCount} package entr{(changedEntryCount == 1 ? "y" : "ies")}) to the PCC."
            : $"Committed the entire dialogue cache ({pendingRuntimes.Length} changed node(s)) to the PCC.") + saveStatus;
    }

    private void DialogueCacheSave_Click(object sender, RoutedEventArgs e) => SaveDialogueCachePresetInteractively();

    private void DialogueCachePresets_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new DialogueCachePresetDialog(SaveDialogueCachePreset, IsDialogueCachePresetCompatible)
        {
            Owner = Window.GetWindow(this),
        };
        if (dialog.ShowDialog() != true || dialog.SelectedPreset is not { } preset)
        {
            return;
        }

        FileInfo sourceInfo = new(preset.SourceFilePath);
        bool sourceChanged = sourceInfo.Exists
                             && (sourceInfo.Length != preset.SourceFileSize
                                 || sourceInfo.LastWriteTimeUtc > preset.SourceLastWriteUtc.AddSeconds(1));
        if (sourceChanged
            && MessageBox.Show(Window.GetWindow(this),
                "This PCC changed after the cache was saved. Export identities will be revalidated while loading. Continue?",
                "Load Dialogue Cache", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }
        if (!TryRestoreDialogueCachePreset(preset, out string error))
        {
            MessageBox.Show(Window.GetWindow(this), $"Unable to load the dialogue cache: {error}",
                "Load Dialogue Cache", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        ResetDialogueWorkingMemoryHistory();
        StartDialogueTimelinePlaybackAt(0, reconstruct: true);
    }

    private void UpdateDialogueNodeCommitButton()
    {
        if (DialogueNodeCommitButton is null)
        {
            return;
        }
        DialogueNodeCommitButton.Visibility = isDialogueConversationPreview
            ? Visibility.Visible
            : Visibility.Collapsed;
        DialogueNodeCommitButton.IsEnabled = activeDialogueSegmentRuntime?.HasPendingChanges == true;
        DialogueNodeCommitButton.Content = activeDialogueSegmentRuntime?.HasPendingChanges == true
            ? "Commit Node *"
            : "Commit Node";
        if (DialogueCacheCommitAllButton is not null)
        {
            bool hasPendingCacheChanges = GetAllCachedDialogueRuntimes().Any(runtime => runtime.HasPendingChanges);
            DialogueCacheCommitAllButton.Visibility = isDialogueConversationPreview
                ? Visibility.Visible
                : Visibility.Collapsed;
            DialogueCacheCommitAllButton.IsEnabled = hasPendingCacheChanges;
            DialogueCacheCommitAllButton.Content = hasPendingCacheChanges
                ? "Commit All *"
                : "Commit All";
        }
    }

    private void DialogueTimelineSlider_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        resumeDialogueTimelineAfterScrub = isPlayingDialogueTimeline;
        PauseDialogueTimeline();
    }

    private void DialogueTimelineSlider_PreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!resumeDialogueTimelineAfterScrub)
        {
            return;
        }
        resumeDialogueTimelineAfterScrub = false;
        StartDialogueTimelinePlayback();
    }

    private void DialogueTimelineSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!updatingDialogueTimelineSlider && dialogueNodePreview is not null)
        {
            float targetTime = (float)e.NewValue;
            ApplyDialogueTimelineAtTime(targetTime, reconstruct: RequiresDialogueTimelineReconstruction(targetTime));
        }
    }

    private void ToggleDialogueTimelineGoTo()
    {
        if (isDialogueConversationPreview && dialogueTimelineSegments.Count > 0)
        {
            DialogueTimelineGoToPopup.IsOpen = !DialogueTimelineGoToPopup.IsOpen;
        }
    }

    private void DialogueTimelineGoToButton_Click(object sender, RoutedEventArgs e) =>
        ToggleDialogueTimelineGoTo();

    private void DialogueTimelineGoToPopup_Opened(object sender, EventArgs e)
    {
        DialogueTimelineGoToList.SelectedItem = null;
        DialogueTimelineGoToSearchBox.Clear();
        RefreshDialogueTimelineGoToSegments();
        DialogueTimelineGoToSearchBox.Focus();
    }

    private void DialogueTimelineGoToSearchBox_TextChanged(object sender, TextChangedEventArgs e) =>
        RefreshDialogueTimelineGoToSegments();

    private void RefreshDialogueTimelineGoToSegments()
    {
        string searchText = DialogueTimelineGoToSearchBox?.Text;
        DialogueTimelineSegment[] matchingSegments = dialogueTimelineSegments
            .Where(segment => string.IsNullOrWhiteSpace(searchText)
                              || segment.DisplayLabel.Contains(searchText,
                                  StringComparison.CurrentCultureIgnoreCase))
            .ToArray();
        dialogueTimelineGoToSegments.Clear();
        foreach (DialogueTimelineSegment segment in matchingSegments)
        {
            dialogueTimelineGoToSegments.Add(segment);
        }
    }

    private void DialogueTimelineGoToSearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            DialogueTimelineGoToPopup.IsOpen = false;
            e.Handled = true;
        }
        else if (e.Key == Key.Down && DialogueTimelineGoToList.Items.Count > 0)
        {
            DialogueTimelineGoToList.SelectedIndex = 0;
            DialogueTimelineGoToList.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && DialogueTimelineGoToList.Items.Count > 0)
        {
            GoToDialogueTimelineSegment(DialogueTimelineGoToList.SelectedItem as DialogueTimelineSegment
                                        ?? DialogueTimelineGoToList.Items[0] as DialogueTimelineSegment);
            e.Handled = true;
        }
    }

    private void DialogueTimelineGoToList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            DialogueTimelineGoToPopup.IsOpen = false;
            e.Handled = true;
        }
        else if (e.Key == Key.Enter
                 && DialogueTimelineGoToList.SelectedItem is DialogueTimelineSegment segment)
        {
            GoToDialogueTimelineSegment(segment);
            e.Handled = true;
        }
    }

    private void DialogueTimelineGoToList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DialogueTimelineGoToList.SelectedItem is DialogueTimelineSegment segment)
        {
            GoToDialogueTimelineSegment(segment);
        }
    }

    private void GoToDialogueTimelineSegment(DialogueTimelineSegment segment)
    {
        if (segment is null)
        {
            return;
        }

        DialogueTimelineGoToPopup.IsOpen = false;
        updatingDialogueTimelineSelection = true;
        DialogueTimelineListBox.SelectedItem = segment;
        updatingDialogueTimelineSelection = false;
        DialogueTimelineListBox.ScrollIntoView(segment);
        Dispatcher.BeginInvoke(() =>
        {
            if (DialogueTimelineListBox.ItemContainerGenerator.ContainerFromItem(segment)
                is FrameworkElement container)
            {
                container.BringIntoView();
            }
        }, DispatcherPriority.Background);
        UpdateActiveDialogueSceneShopChoices(segment);
        PlayDialogueTimelineSegmentFromStart(segment);
    }

    private void DialogueTimelineNode_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!updatingDialogueTimelineSelection
            && sender is ListBox { SelectedItem: DialogueTimelineSegment segment })
        {
            UpdateActiveDialogueSceneShopChoices(segment);
            PlayDialogueTimelineSegmentFromStart(segment);
        }
    }

    private void DialogueTimelineNode_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ListBox timelineList
            || e.OriginalSource is not DependencyObject source
            || ItemsControl.ContainerFromElement(timelineList, source) is not ListBoxItem { DataContext: DialogueTimelineSegment segment })
        {
            return;
        }

        updatingDialogueTimelineSelection = true;
        timelineList.SelectedItem = segment;
        updatingDialogueTimelineSelection = false;
        UpdateActiveDialogueSceneShopChoices(segment);
        PlayDialogueTimelineSegmentFromStart(segment);
        e.Handled = true;
    }

    private void DialogueSceneShopComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (updatingDialogueSceneShopControls
            || sender is not ComboBox { DataContext: DialogueSceneShopChoice choice } comboBox)
        {
            return;
        }

        DialogueSceneShopOption selectedOption = comboBox.SelectedItem as DialogueSceneShopOption;
        int selectedSceneUIndex = selectedOption?.SceneGroup?.UIndex ?? 0;
        DialogueSceneShopSelectionKey selectionKey =
            GetDialogueSceneShopSelectionKey(choice.Segment, choice.InterpData);
        int previousSceneUIndex = dialogueSceneShopSelections.GetValueOrDefault(selectionKey);
        if (selectedSceneUIndex == previousSceneUIndex)
        {
            return;
        }

        if (selectedSceneUIndex == 0)
        {
            dialogueSceneShopSelections.Remove(selectionKey);
        }
        else
        {
            dialogueSceneShopSelections[selectionKey] = selectedSceneUIndex;
        }

        IReadOnlyList<DialogueTimelineSegment> affectedSegments = [choice.Segment];
        DialogueTimelineSegment awaitingSegment = affectedSegments
            .FirstOrDefault(segment => segment.IsAwaitingSceneShopChoice);
        bool playNodeAfterSelection = awaitingSegment is not null
                                      && !HasUnresolvedDialogueSceneShopChoice(awaitingSegment);
        UpdateDialogueSceneShopAwaitingStates();
        if (affectedSegments.Where(segment => !HasUnresolvedDialogueSceneShopChoice(segment))
            .Any(segment => !SelectCachedDialogueSceneShopRuntime(segment)))
        {
            updatingDialogueSceneShopControls = true;
            try
            {
                choice.SelectedOption = choice.Options.FirstOrDefault(option =>
                    option.SceneGroup.UIndex == previousSceneUIndex);
                if (previousSceneUIndex == 0)
                {
                    dialogueSceneShopSelections.Remove(selectionKey);
                }
                else
                {
                    dialogueSceneShopSelections[selectionKey] = previousSceneUIndex;
                }
            }
            finally
            {
                updatingDialogueSceneShopControls = false;
            }
            dialogueAuthoredCameraDefaults.Clear();
            IndexDialogueAuthoredCameraDefaults();
            UpdateDialogueSceneShopAwaitingStates();
            return;
        }

        // All branch-specific playback data was constructed with the initial cache. Selection only
        // switches to one of those runtimes and projects its inherited state through the active path.
        BuildDialogueRuntimeActorSnapshots();
        activeDialogueTimelineSegment = null;
        activeDialogueSegmentRuntime = null;
        ResetDialogueTimelineActorGestures();
        SceneStatus = $"SceneShop path selected for {string.Join(", ", affectedSegments.Select(segment => segment.NodeLabel))}.";
        if (playNodeAfterSelection)
        {
            StartDialogueTimelinePlaybackAt(awaitingSegment.StartTime, reconstruct: true);
        }
        else
        {
            ApplyDialogueTimelineAtTime(dialogueTimelineCurrentTime, reconstruct: true);
        }
    }

    private void PlayDialogueTimelineSegmentFromStart(DialogueTimelineSegment segment)
    {
        PauseDialogueTimeline();
        bool selectedDifferentBranch = !dialogueTimelineActivePath.Contains(segment);
        bool navigatingBackward = !selectedDifferentBranch
                                  && segment.StartTime < dialogueTimelineCurrentTime - 0.0001f;
        if (selectedDifferentBranch || navigatingBackward)
        {
            // A seek back to a choice point invalidates every decision made after that point.
            // Clicking an off-path node is itself the new explicit choice, so only its downstream
            // choices are cleared before selecting the route to it.
            ClearDialogueBranchSelectionsFrom(segment);
            ClearDialogueSceneShopSelectionsFrom(segment);
        }
        if (selectedDifferentBranch && !SelectDialogueTimelinePathTo(segment))
        {
            return;
        }
        ForceCachedDialogueSegmentReactivation(segment);
        StartDialogueTimelinePlaybackAt(segment.StartTime, reconstruct: true);
    }

    private void ForceCachedDialogueSegmentReactivation(DialogueTimelineSegment segment)
    {
        RefreshDialogueWorkingPackageNodeRuntimeIfNeeded(segment);
        if (isDialogueConversationPreview
            && dialogueRuntimeCache.ContainsKey(segment)
            && ReferenceEquals(activeDialogueTimelineSegment, segment))
        {
            activeDialogueTimelineSegment = null;
            activeDialogueSegmentRuntime = null;
        }
    }

    private bool RequiresDialogueTimelineReconstruction(float targetTime) =>
        targetTime < dialogueTimelineCurrentTime
        || activeDialogueTimelineSegment is null
        || targetTime < activeDialogueTimelineSegment.StartTime
        || targetTime >= activeDialogueTimelineSegment.EndTime;

    private void ApplyDialogueTimelineAtTime(float globalTime, bool reconstruct)
    {
        if (dialogueTimelineActivePath.Count == 0)
        {
            return;
        }

        bool movingBackward = globalTime < dialogueTimelineCurrentTime - 0.0001f;
        float endTime = GetDialogueTimelineEndTime();
        globalTime = Math.Clamp(globalTime, 0, endTime);
        DialogueTimelineSegment pendingSceneShop = GetPendingDialogueSceneShopSegment();
        bool waitingForSceneShop = pendingSceneShop is not null
                                   && globalTime >= pendingSceneShop.StartTime - 0.0001f;
        DialogueTimelineSegment target = waitingForSceneShop
            ? dialogueTimelineActivePath.TakeWhile(segment => segment.StartTime < pendingSceneShop.StartTime)
                .LastOrDefault()
            : dialogueTimelineActivePath.FirstOrDefault(segment => globalTime < segment.EndTime)
              ?? dialogueTimelineActivePath[^1];
        if (movingBackward && target is not null)
        {
            bool choicesCleared = ClearDialogueBranchSelectionsFrom(target);
            choicesCleared |= ClearDialogueSceneShopSelectionsFrom(target);
            if (choicesCleared)
            {
                endTime = GetDialogueTimelineEndTime();
                globalTime = Math.Clamp(globalTime, 0, endTime);
                pendingSceneShop = GetPendingDialogueSceneShopSegment();
                waitingForSceneShop = pendingSceneShop is not null
                                      && globalTime >= pendingSceneShop.StartTime - 0.0001f;
                target = waitingForSceneShop
                    ? dialogueTimelineActivePath.TakeWhile(segment =>
                            segment.StartTime < pendingSceneShop.StartTime)
                        .LastOrDefault()
                    : dialogueTimelineActivePath.FirstOrDefault(segment => globalTime < segment.EndTime)
                      ?? dialogueTimelineActivePath[^1];
            }
        }
        if (waitingForSceneShop && target is null)
        {
            PauseDialogueTimeline();
            dialogueTimelineCurrentTime = pendingSceneShop.StartTime;
            SceneStatus = $"Choose a SceneShop path before {pendingSceneShop.NodeLabel} can play.";
            UpdateDialogueTimelineControls();
            SceneViewer?.MarkRenderDirty();
            return;
        }
        if (isDialogueConversationPreview && target is not null
                                          && (reconstruct
                                              || !dialogueRuntimeCache.ContainsKey(target)
                                              || pendingDialogueWorkingPackageNodeRefreshes.ContainsKey(target)
                                              || pendingDialogueWorkingMemoryDerivedRefreshes.Contains(target)))
        {
            RefreshDialogueWorkingPackageNodeRuntimeIfNeeded(target);
            EnsureDialogueRuntimeCached(target);
        }
        bool useCachedRuntime = isDialogueConversationPreview && dialogueRuntimeCache.Count > 0;
        if (reconstruct && useCachedRuntime)
        {
            // Cached activation replaces every actor's movement and gesture state below. Do not
            // clear the live players first: rendering that intermediate bind pose is what caused
            // actors to T-pose when navigating backward.
            activeDialogueTimelineSegment = null;
            activeDialogueSegmentRuntime = null;
            playbackActors.Clear();
        }
        if (reconstruct && !useCachedRuntime)
        {
            activeDialogueTimelineSegment = null;
            ResetDialogueTimelineActorGestures();
            foreach (DialogueNodePreviewActor actor in dialogueNodePreview.Actors)
            {
                PreviewActorConfiguration configuredActor = previewActors.FirstOrDefault(candidate =>
                    string.Equals(candidate.ActorTag, actor.ActorTag, StringComparison.OrdinalIgnoreCase));
                if (configuredActor is not null)
                {
                    configuredActor.Origin = actor.Origin;
                }
            }

            foreach (DialogueTimelineSegment segment in dialogueTimelineActivePath.TakeWhile(segment => segment.StartTime < target.StartTime))
            {
                ActivateDialogueTimelineSegment(segment);
                ApplyPlaybackAtTime(segment.Duration, playAudio: false);
            }
        }

        ActivateDialogueTimelineSegment(target);
        float localTime = waitingForSceneShop
            ? target.Duration
            : Math.Clamp(globalTime - target.StartTime, 0, target.Duration);
        ApplyPlaybackAtTime(localTime, playAudio: isPlayingDialogueTimeline && !waitingForSceneShop);
        dialogueTimelineCurrentTime = globalTime;
        if (waitingForSceneShop)
        {
            PauseDialogueTimeline();
            SceneStatus = $"Choose a SceneShop path before {pendingSceneShop.NodeLabel} can play.";
        }
        UpdateDialogueTimelineControls();
        SceneViewer?.MarkRenderDirty();
    }

    private void ActivateDialogueTimelineSegment(DialogueTimelineSegment segment)
    {
        RefreshDialogueWorkingPackageNodeRuntimeIfNeeded(segment);
        EnsureDialogueRuntimeCached(segment);
        if (ReferenceEquals(activeDialogueTimelineSegment, segment))
        {
            return;
        }

        IReadOnlyDictionary<string, CameraOrigin> liveInheritedOrigins = null;
        IReadOnlyDictionary<string, DialogueGesturePoseState> liveInheritedGestureStates = null;
        if (activeDialogueTimelineSegment is not null
            && segment.StartTime >= activeDialogueTimelineSegment.EndTime)
        {
            // InterpTrackInstMove leaves the actor at its last evaluated transform. Finalize the
            // outgoing node before replacing its cached runtime so a node without a TrackMove can
            // inherit the exact last key instead of the preceding rendered frame or scene origin.
            ApplyPlaybackAtTime(activeDialogueTimelineSegment.Duration, playAudio: false);
            liveInheritedOrigins = previewActors.ToDictionary(actor => actor.ActorTag,
                actor => actor.Origin, StringComparer.OrdinalIgnoreCase);
            liveInheritedGestureStates = activeDialogueSegmentRuntime?.EndActorGestureStates;
        }

        if (isDialogueConversationPreview
            && dialogueRuntimeCache.TryGetValue(segment, out DialogueSegmentRuntime cachedRuntime))
        {
            ActivateCachedDialogueRuntime(cachedRuntime, liveInheritedOrigins, liveInheritedGestureStates);
            return;
        }

        Dictionary<string, CameraOrigin> actorOrigins = previewActors.ToDictionary(actor => actor.ActorTag,
            actor => actor.Origin, StringComparer.OrdinalIgnoreCase);
        dialogueNodePreview = dialogueNodePreview with
        {
            Node = segment.Node,
            VoStartTime = GetDialoguePreviewVoStartTime(segment.Node.InterpData,
                GetSelectedSceneShopGroup(segment.Node.InterpData))
        };
        ExportEntry trackMove = FindSelectedDialoguePreviewTrackMove(segment.Node.InterpData);
        if (trackMove is not null)
        {
            loadingDialogueTimelineSegment = true;
            try
            {
                LoadExport(trackMove);
            }
            finally
            {
                loadingDialogueTimelineSegment = false;
            }
            foreach (PreviewActorConfiguration actor in previewActors)
            {
                if (actorOrigins.TryGetValue(actor.ActorTag, out CameraOrigin origin))
                {
                    actor.Origin = origin;
                }
            }
            ConfigureDialoguePreviewPlayback();
            PrepareDialogueTimelineActorPlayback();
        }
        else
        {
            RefreshAvailableGestureTracksForInterpData(segment.Node.InterpData);
            ConfigureDialoguePreviewPlayback(configureTrackPlayback: false);
            PrepareDialogueTimelineActorPlayback(includeMovementTracks: false);
        }
        segment.IsVisited = true;
        activeDialogueTimelineSegment = segment;
        RefreshDialogueStageCameraEditor(segment.Node);
    }

    private void ActivateCachedDialogueRuntime(DialogueSegmentRuntime runtime,
        IReadOnlyDictionary<string, CameraOrigin> liveInheritedOrigins = null,
        IReadOnlyDictionary<string, DialogueGesturePoseState> liveInheritedGestureStates = null)
    {
        DialoguePreviewSoundpanel.StopPlaying();
        FaceOnlyVoSoundpanel.StopPlaying();
        DialoguePreviewSoundpanel.UnloadExport();
        FaceOnlyVoSoundpanel.UnloadExport();
        dialoguePreviewAudioStarted = false;
        faceOnlyVoAudioStarted = false;
        activeFaceOnlyVoEvent = null;

        suppressDialogueCacheEditTracking = true;
        try
        {
            dialogueNodePreview = dialogueNodePreview with
            {
                Node = runtime.Segment.Node,
                VoStartTime = GetDialogueNodeVoStartTime(runtime.Segment.Node)
            };
            foreach (PreviewActorConfiguration actor in previewActors)
            {
                CameraOrigin cachedStart = runtime.StartActorOrigins.GetValueOrDefault(actor.ActorTag, actor.Origin);
                CameraOrigin? actorOverride = runtime.ActorOriginOverrides.TryGetValue(actor.ActorTag,
                    out CameraOrigin overrideOrigin)
                    ? overrideOrigin
                    : null;
                CameraOrigin? liveInherited = liveInheritedOrigins is not null
                                                  && liveInheritedOrigins.TryGetValue(actor.ActorTag,
                                                      out CameraOrigin liveOrigin)
                    ? liveOrigin
                    : null;
                bool hasMovementTrack = runtime.ActorTrackAssignments.TryGetValue(actor.ActorTag,
                                            out TrackMovePlaybackOption movementTrack)
                                        && movementTrack?.Model?.Keyframes is { Count: > 0 };
                actor.Origin = ResolveDialogueActorStartOrigin(cachedStart, actorOverride, liveInherited,
                    hasMovementTrack);
            }

            availableTrackMoves.Clear();
            availableTrackMoves.AddRange(runtime.TrackMoves);
            availableExtraTrackMoves.Clear();
            foreach (TrackMovePlaybackOption option in runtime.ExtraTrackMoves)
            {
                availableExtraTrackMoves.Add(option);
            }
            availableDirectorTracks.Clear();
            foreach (DirectorPlaybackOption option in runtime.DirectorTracks)
            {
                availableDirectorTracks.Add(option);
            }
            dialoguePreviewCameraActors.Clear();
            dialoguePreviewCameraActors.AddRange(runtime.CameraTracks);
            primaryTrackMove = runtime.PrimaryTrackMove;

            previewActorTrackAssignments.Clear();
            foreach (PreviewActorConfiguration actor in previewActors)
            {
                if (runtime.ActorTrackAssignments.TryGetValue(actor.ActorTag, out TrackMovePlaybackOption trackMove))
                {
                    previewActorTrackAssignments[actor] = trackMove;
                }
            }
            availableGestureTracks.Clear();
            foreach (GestureTrackOption gesture in runtime.GestureTracks)
            {
                availableGestureTracks.Add(gesture);
            }
            previewActorGestureAssignments.Clear();
            foreach (PreviewActorConfiguration actor in previewActors)
            {
                if (runtime.ActorGestureAssignments.TryGetValue(actor.ActorTag, out GestureTrackOption gesture))
                {
                    previewActorGestureAssignments[actor] = gesture;
                    DialogueGesturePoseState inheritedGestureState = liveInheritedGestureStates is not null
                                                                     && liveInheritedGestureStates.TryGetValue(
                                                                         actor.ActorTag, out DialogueGesturePoseState liveState)
                        ? liveState
                        : runtime.StartActorGestureStates.GetValueOrDefault(actor.ActorTag);
                    float? startingPoseTimeOverride = ResolveStartingPoseContinuationTime(gesture,
                        inheritedGestureState);
                    ApplyAssignedGestureToActor(actor, runtime.Segment.Duration, startingPoseTimeOverride);
                }
                else if (previewActorAnimationStates.TryGetValue(actor, out PreviewActorAnimationState heldAnimationState))
                {
                    if (runtime.StartActorGesturePoses.TryGetValue(actor.ActorTag, out Matrix4x4[] heldPose))
                    {
                        heldAnimationState.SetHeldGesturePose(heldPose);
                    }
                    else
                    {
                        heldAnimationState.Clear();
                    }
                    UpdatePreviewActorSkinning(actor);
                }
            }
            actorDirectionTracks.Clear();
            actorDirectionTracks.AddRange(runtime.DirectionTracks);
            faceOnlyVoEvents.Clear();
            faceOnlyVoEvents.AddRange(runtime.FaceOnlyVoEvents);

            ClearDialoguePreviewFaceFx();
            foreach (PreviewActorConfiguration actor in previewActors)
            {
                AttachDialoguePreviewFaceFxAsset(actor);
            }
            if (runtime.MainFaceFx is { } faceFx
                && previewActorAnimationStates.TryGetValue(faceFx.Actor, out PreviewActorAnimationState animationState))
            {
                if (faceFx.AnimSet is not null)
                {
                    dialoguePreviewFaceFxAnimSets[faceFx.Actor] = faceFx.AnimSet;
                }
                animationState.SetFaceFx(faceFx.Asset, faceFx.AnimSet, faceFx.Line, faceFx.TimelineOffset);
                UpdatePreviewActorSkinning(faceFx.Actor);
            }

            updatingMulticamControls = true;
            selectedDirectorPlayback = runtime.DirectorTracks.FirstOrDefault(option => option.DirectorTrack is not null)
                                       ?? DirectorPlaybackOption.None;
            playDirectorMulticam = selectedDirectorPlayback.Cuts.Count > 0;
            selectedExtraTrackMove = playDirectorMulticam
                ? TrackMovePlaybackOption.None
                : runtime.ExtraTrackMoves.FirstOrDefault(option => option.TrackMove is not null)
                  ?? TrackMovePlaybackOption.None;
            playExtraTrackMove = !playDirectorMulticam && selectedExtraTrackMove.TrackMove is not null;
            DirectorTrackComboBox.SelectedItem = selectedDirectorPlayback;
            ExtraTrackMoveComboBox.SelectedItem = selectedExtraTrackMove;
            DirectorMulticamCheckBox.IsChecked = playDirectorMulticam;
            ExtraTrackMoveCheckBox.IsChecked = playExtraTrackMove;
            updatingMulticamControls = false;

            activeDialogueSegmentRuntime = runtime;
            activeDialogueTimelineSegment = runtime.Segment;
            runtime.Segment.IsVisited = true;
            RefreshDialogueStageCameraEditor(runtime.Segment.Node);
            if (primaryTrackMove is not null)
            {
                RefreshKeyframeTrackMoveTabs();
                CurrentExportName = $"{primaryTrackMove.TrackMove.UIndex}: {primaryTrackMove.TrackMove.InstancedFullPath}";
            }
            else
            {
                UnregisterKeyframes();
                characterTrackMoves.Clear();
                cameraTrackMoves.Clear();
                KeyframeList.ItemsSource = null;
                FovKeyframeList.ItemsSource = null;
                SelectedKeyframe = null;
                SelectedFovKeyframe = null;
                CurrentExportName = $"{runtime.Segment.NodeLabel}: no TrackMove";
            }
            PrepareDialogueTimelineActorPlayback();
            SynchronizePreviewActorControls();
            UpdatePreviewActorTrackAssignmentControls();
        }
        finally
        {
            suppressDialogueCacheEditTracking = false;
        }
        NavigateDialoguePackageEditorToActiveNode();
        UpdateDialogueNodeCommitButton();
    }

    internal static CameraOrigin ResolveDialogueActorStartOrigin(CameraOrigin cachedStart,
        CameraOrigin? actorOverride, CameraOrigin? liveInheritedOrigin, bool hasMovementTrack)
        => actorOverride
           ?? (!hasMovementTrack ? liveInheritedOrigin : null)
           ?? cachedStart;

    private void PrepareDialogueTimelineActorPlayback(bool includeMovementTracks = true)
    {
        playbackActors.Clear();
        foreach (PreviewActorConfiguration actor in previewActors)
        {
            TrackMovePlaybackOption trackMove = includeMovementTracks
                ? previewActorTrackAssignments.GetValueOrDefault(actor)
                : null;
            CameraOrigin originalOrigin = actor.Origin;
            playbackActors.Add(new PreviewActorPlaybackState
            {
                Actor = actor,
                TrackMove = trackMove,
                OriginalOrigin = originalOrigin,
                MoveFrame = GetTrackMoveFrame(trackMove)
            });
        }
        isPlayingActor = playbackActors.Count > 0;
        isPlayingMove = false;
        dialoguePreviewAudioStarted = false;
        faceOnlyVoAudioStarted = false;
        activeFaceOnlyVoEvent = null;
    }

    private void ResetDialogueTimelineActorGestures()
    {
        previewActorGestureAssignments.Clear();
        foreach (KeyValuePair<PreviewActorConfiguration, PreviewActorAnimationState> pair in previewActorAnimationStates)
        {
            pair.Value.Clear();
            UpdatePreviewActorSkinning(pair.Key);
        }
        if (!isDialogueConversationPreview)
        {
            previewActorGesturePackageCache.ReleasePackages();
        }
    }

    private void PauseDialogueTimeline()
    {
        isPlayingDialogueTimeline = false;
        if (FindName("DialogueTimelinePlayButton") is Button playButton)
        {
            playButton.Content = "Play";
        }
        RenderContext.ForceContinuousRendering = false;
        DialoguePreviewSoundpanel.StopPlaying();
        FaceOnlyVoSoundpanel.StopPlaying();
        dialoguePreviewAudioStarted = false;
        faceOnlyVoAudioStarted = false;
        UpdateDialogueTimelineControls();
        SceneViewer?.MarkRenderDirty();
    }

    private float GetDialogueTimelineEndTime()
    {
        float authoredEnd = dialogueTimelineActivePath.LastOrDefault()?.EndTime ?? 0;
        return ResolveDialogueTimelineEndForSceneShop(authoredEnd,
            dialogueTimelineActivePath.Where(HasUnresolvedDialogueSceneShopChoice)
                .Select(segment => segment.StartTime));
    }

    private static bool ShouldRefreshPlaybackUi(ref long lastRefreshTimestamp, bool force = false)
    {
        long timestamp = Stopwatch.GetTimestamp();
        if (!force && lastRefreshTimestamp != 0
                   && timestamp - lastRefreshTimestamp < Stopwatch.Frequency / PlaybackUiFramesPerSecond)
        {
            return false;
        }

        lastRefreshTimestamp = timestamp;
        return true;
    }

    private void UpdateDialogueTimelineControls()
    {
        if (!ShouldRefreshPlaybackUi(ref lastDialogueTimelineUiRefreshTimestamp,
                force: !isPlayingDialogueTimeline))
        {
            return;
        }

        if (FindName("DialogueTimelineSlider") is not Slider slider
            || FindName("DialogueTimelineTimeText") is not TextBlock timeText)
        {
            return;
        }
        float endTime = GetDialogueTimelineEndTime();
        updatingDialogueTimelineSlider = true;
        slider.Maximum = endTime;
        slider.Value = Math.Clamp(dialogueTimelineCurrentTime, 0, endTime);
        updatingDialogueTimelineSlider = false;
        timeText.Text = $"{dialogueTimelineCurrentTime:0.00} / {endTime:0.00}";
        if (FindName("DialogueTimelineListBox") is ListBox timelineList)
        {
            DialogueTimelineSegment pendingSceneShop = GetPendingDialogueSceneShopSegment();
            bool waitingForSceneShop = pendingSceneShop is not null
                                       && dialogueTimelineCurrentTime >= pendingSceneShop.StartTime - 0.0001f;
            DialogueTimelineSegment currentSegment = waitingForSceneShop
                ? pendingSceneShop
                : activeDialogueTimelineSegment is not null
                                                     && dialogueTimelineActivePath.Contains(activeDialogueTimelineSegment)
                ? activeDialogueTimelineSegment
                : dialogueTimelineActivePath.FirstOrDefault(segment =>
                    dialogueTimelineCurrentTime >= segment.StartTime && dialogueTimelineCurrentTime < segment.EndTime)
                  ?? dialogueTimelineActivePath.LastOrDefault();
            bool selectionChanged = !ReferenceEquals(timelineList.SelectedItem, currentSegment);
            updatingDialogueTimelineSelection = true;
            timelineList.SelectedItem = currentSegment;
            if (selectionChanged && currentSegment is not null)
            {
                timelineList.ScrollIntoView(currentSegment);
                Dispatcher.BeginInvoke(() =>
                {
                    if (timelineList.ItemContainerGenerator.ContainerFromItem(currentSegment)
                        is FrameworkElement container)
                    {
                        container.BringIntoView();
                    }
                }, DispatcherPriority.Background);
            }
            updatingDialogueTimelineSelection = false;
            UpdateActiveDialogueSceneShopChoices(currentSegment);
        }
    }

    private void ApplyPlaybackAtTime(float time, bool playAudio = true)
    {
        playbackCurrentTime = time;
        ApplyDialogueLightingAtTime(time);
        ApplyDialogueVisibilityAtTime(time);
        if (isPlayingActor)
        {
            ApplyActorsAtTime(time);
            if (faceOnlyVoEvents.Count > 0)
            {
                ApplyFaceOnlyVoAtTime(time, playAudio);
            }
            if (playAudio)
            {
                UpdateDialoguePreviewAudio(time);
            }
            UpdateAdditionalCameraPlayback(time);
        }
        else
        {
            ApplyCameraAtTime(time);
        }
        UpdateViewportHud();
    }

    private void SetPlaybackRangeForCurrentMode(bool includeActorTracks = false)
    {
        IReadOnlyList<CurveEditor3DKeyframe> initialKeys = includeActorTracks
                                                          && playbackActors.FirstOrDefault(state =>
                                                              state.TrackMove?.Model?.Keyframes.Count > 0) is { } firstActor
            ? firstActor.TrackMove.Model.Keyframes
            : ActiveModel.Keyframes;
        playbackStartTime = initialKeys[0].Time;
        playbackEndTime = initialKeys[^1].Time;
        IncludeFovPlaybackRange(ActiveTrackMoveOption);

        if (includeActorTracks)
        {
            foreach (PreviewActorPlaybackState state in playbackActors)
            {
                if (state.TrackMove?.Model?.Keyframes is not { Count: > 0 } actorKeys)
                {
                    continue;
                }
                playbackStartTime = MathF.Min(playbackStartTime, actorKeys[0].Time);
                playbackEndTime = MathF.Max(playbackEndTime, actorKeys[^1].Time);
            }
            if (dialogueNodePreview?.Node.InterpData?.GetProperty<FloatProperty>("InterpLength") is { } interpLength)
            {
                playbackStartTime = MathF.Min(playbackStartTime, 0);
                playbackEndTime = MathF.Max(playbackEndTime, interpLength.Value);
            }
        }

        if (playExtraTrackMove && selectedExtraTrackMove?.Model.Keyframes is { Count: > 0 } extraKeys)
        {
            playbackStartTime = MathF.Min(playbackStartTime, extraKeys[0].Time);
            playbackEndTime = MathF.Max(playbackEndTime, extraKeys[^1].Time);
            IncludeFovPlaybackRange(selectedExtraTrackMove);
        }

        if (playDirectorMulticam && selectedDirectorPlayback?.Cuts is { Count: > 0 } cuts)
        {
            playbackStartTime = MathF.Min(playbackStartTime, cuts[0].Time);
            playbackEndTime = MathF.Max(playbackEndTime, cuts[^1].Time);
            foreach (DirectorCameraCut cut in cuts)
            {
                if (cut.Camera?.Model.Keyframes is { Count: > 0 } cameraKeys)
                {
                    playbackStartTime = MathF.Min(playbackStartTime, cameraKeys[0].Time);
                    playbackEndTime = MathF.Max(playbackEndTime, cameraKeys[^1].Time);
                    IncludeFovPlaybackRange(cut.Camera);
                }
            }
        }
    }

    private void IncludeFovPlaybackRange(TrackMovePlaybackOption camera)
    {
        if (camera?.FovModel?.Keyframes is not { Count: > 0 } fovKeys)
        {
            return;
        }

        playbackStartTime = MathF.Min(playbackStartTime, fovKeys[0].Time);
        playbackEndTime = MathF.Max(playbackEndTime, fovKeys[^1].Time);
    }

    private TrackMovePlaybackOption GetPlaybackCameraOption(float time)
    {
        if (GetPlaybackDirectorCut(time) is { Camera: not null } directorCut)
        {
            return directorCut.Camera;
        }

        return availableTrackMoves.FirstOrDefault(option => ReferenceEquals(option.Model, ActiveModel))
               ?? primaryTrackMove;
    }

    private DirectorCameraCut GetPlaybackDirectorCut(float time)
    {
        if (!playDirectorMulticam || selectedDirectorPlayback?.Cuts is not { Count: > 0 } cuts)
        {
            return null;
        }

        DirectorCameraCut cut = cuts[0];
        foreach (DirectorCameraCut candidate in cuts)
        {
            if (candidate.Time > time)
            {
                break;
            }
            cut = candidate;
        }
        return cut;
    }

    private static CameraOrigin EvaluateTrackMove(TrackMovePlaybackOption trackMove, float time)
        => EvaluateTrackMove(trackMove?.Model, time, trackMove?.UseQuaternionInterpolation == true);

    internal static CameraOrigin EvaluateTrackMove(CurveEditor3DModel trackModel, float time,
        bool useQuaternionInterpolation = false)
    {
        Vector3 location = trackModel?.PositionTrack?.Eval(time, Vector3.Zero) ?? Vector3.Zero;
        Vector3 rotation = useQuaternionInterpolation
            ? EvaluateQuaternionTrackRotation(trackModel, time)
            : trackModel?.RotationTrack?.Eval(time, Vector3.Zero) ?? Vector3.Zero;
        return new CameraOrigin(location, rotation);
    }

    private static Vector3 EvaluateQuaternionTrackRotation(CurveEditor3DModel trackModel, float time)
    {
        IReadOnlyList<InterpCurvePoint<Vector3>> points = trackModel?.RotationTrack?.Points;
        if (points is not { Count: > 0 })
        {
            return Vector3.Zero;
        }
        if (points.Count == 1 || time <= points[0].InVal)
        {
            return points[0].OutVal;
        }
        if (time >= points[^1].InVal)
        {
            return points[^1].OutVal;
        }

        int upperIndex = 1;
        while (upperIndex < points.Count && points[upperIndex].InVal < time)
        {
            upperIndex++;
        }
        InterpCurvePoint<Vector3> lower = points[upperIndex - 1];
        InterpCurvePoint<Vector3> upper = points[upperIndex];
        if (lower.InterpMode == EInterpCurveMode.CIM_Constant && time < upper.InVal)
        {
            return lower.OutVal;
        }
        Quaternion lowerRotation = Rotator.FromDegreesVector(lower.OutVal).ToQuaternion();
        Quaternion upperRotation = Rotator.FromDegreesVector(upper.OutVal).ToQuaternion();
        if (Quaternion.Dot(lowerRotation, upperRotation) < 0)
        {
            upperRotation = Quaternion.Negate(upperRotation);
        }
        float alpha = upper.InVal > lower.InVal
            ? Math.Clamp((time - lower.InVal) / (upper.InVal - lower.InVal), 0, 1)
            : 0;
        return Rotator.FromQuaternion(Quaternion.Slerp(lowerRotation, upperRotation, alpha)).GetDegreesVector();
    }

    private static EInterpTrackMoveFrame GetTrackMoveFrame(TrackMovePlaybackOption trackMove) =>
        GetTrackMoveFrame(trackMove?.TrackMove);

    private static EInterpTrackMoveFrame GetTrackMoveFrame(ExportEntry trackMove) =>
        trackMove?.GetProperty<EnumProperty>("MoveFrame")
            .GetEnumValOrDefault(EInterpTrackMoveFrame.IMF_World)
        ?? EInterpTrackMoveFrame.IMF_World;

    private CameraOrigin? TrackAnchorOrigin =>
        ActiveDialogueActorConfiguration?.StageContext.StageOrigin ?? trackAnchorStageContext?.StageOrigin;

    private CameraOrigin ResolveAnchorObjectTrackOrigin(CameraOrigin trackOrigin)
        => TrackAnchorOrigin is { } anchor
            ? InterpTrackMoveTransform.ToWorld(anchor, trackOrigin)
            : trackOrigin;

    private CameraOrigin ResolveCameraTrackOrigin(TrackMovePlaybackOption trackMove, CameraOrigin trackOrigin,
        CameraOrigin? initialOrigin = null)
    {
        EInterpTrackMoveFrame moveFrame = GetTrackMoveFrame(trackMove?.TrackMove ?? ActiveTrackMoveExport);
        if (moveFrame == EInterpTrackMoveFrame.IMF_AnchorObject)
        {
            return ResolveAnchorObjectTrackOrigin(trackOrigin);
        }
        if (moveFrame != EInterpTrackMoveFrame.IMF_RelativeToInitial)
        {
            return trackOrigin;
        }

        string actorTag = GetCameraActorTag(trackMove?.Group);
        if (initialOrigin is null && !string.IsNullOrWhiteSpace(actorTag))
        {
            if (activeDialogueSegmentRuntime?.StartCameraOrigins.TryGetValue(actorTag,
                    out CameraOrigin cachedInitial) == true)
            {
                initialOrigin = cachedInitial;
            }
            else if (dialoguePlacedCameras.TryGetValue(actorTag, out PlacedCameraState placedCamera))
            {
                initialOrigin = placedCamera.Origin;
            }
        }
        return initialOrigin is { } basis
            ? InterpTrackMoveTransform.ToWorld(basis, trackOrigin)
            : trackOrigin;
    }

    private CameraOrigin ResolveActorTrackOrigin(PreviewActorPlaybackState state, CameraOrigin trackOrigin)
    {
        CameraOrigin origin = state.MoveFrame switch
        {
            EInterpTrackMoveFrame.IMF_RelativeToInitial =>
                InterpTrackMoveTransform.ToWorld(state.OriginalOrigin, trackOrigin),
            EInterpTrackMoveFrame.IMF_AnchorObject => ResolveAnchorObjectTrackOrigin(trackOrigin),
            _ => trackOrigin
        };
        Vector3 location = origin.Location;
        if (state.TrackMove?.UsesLegacyStuntActorLocation == true)
        {
            // SFXStuntActor applies this compatibility correction to locations authored before its
            // BodyMesh was moved down by 88 units (see SFXStuntActor.OnTeleport in SFXGame.pcc).
            location.Z -= PreviewBodyMeshRelativeZ;
        }
        if (!ShouldUseActorTrackZ(ActiveDialogueActorConfiguration is not null,
                ActorPlaybackTrackZCheckBox.IsChecked == true))
        {
            location.Z = state.OriginalOrigin.Location.Z;
        }
        return new CameraOrigin(location, origin.Rotation);
    }

    internal static bool ShouldUseActorTrackZ(bool isDialoguePreview, bool manualTrackZEnabled) =>
        isDialoguePreview || manualTrackZEnabled;

    private void ApplyViewportCameraOrigin(CameraOrigin origin)
    {
        const float degreesToRadians = 0.017453292519943295f;
        RenderContext.Camera.Position = origin.Location;
        RenderContext.Camera.Roll = origin.Rotation.X * degreesToRadians;
        RenderContext.Camera.Pitch = origin.Rotation.Y * degreesToRadians;
        RenderContext.Camera.Yaw = origin.Rotation.Z * degreesToRadians;
    }

    private void ApplyViewportCameraAtTime(TrackMovePlaybackOption camera, float time)
    {
        const float defaultFovDegrees = 60f;
        const float degreesToRadians = 0.017453292519943295f;
        camera ??= ActiveTrackMoveOption;
        string actorTag = GetCameraActorTag(camera?.Group);
        float initialFovDegrees = !string.IsNullOrWhiteSpace(actorTag)
                                  && activeDialogueSegmentRuntime?.StartCameraFovs.TryGetValue(actorTag,
                                      out float cachedFov) == true
            ? cachedFov
            : defaultFovDegrees;
        if (camera?.DisableMovement != true)
        {
            CameraOrigin origin = ResolveCameraTrackOrigin(camera, EvaluateTrackMove(camera, time));
            origin = ApplyTrackLookAtRotation(camera, origin, time, null);
            ApplyViewportCameraOrigin(origin);
        }
        RenderContext.Camera.FOV = (camera?.FovTrack?.Eval(time, initialFovDegrees) ?? initialFovDegrees)
                                   * degreesToRadians;
    }

    private void ApplyPlaybackViewportCameraAtTime(float time)
    {
        if (!followCutsceneCamera)
        {
            return;
        }

        if (TryResolveQueuedSwitchCameraAtSegmentEnd(time, out ResolvedSwitchCamera queuedCamera))
        {
            ApplySwitchCamera(queuedCamera);
            return;
        }

        DirectorCameraCut directorCut = GetPlaybackDirectorCut(time);
        if (directorCut?.SwitchCameraTrack is not null
            && TryResolveCachedSwitchCamera(directorCut.SwitchCameraTrack, time, useForNextCamera: false,
                out ResolvedSwitchCamera stageCamera, out string stageCamTag))
        {
            activeCameraHudName = stageCamTag ?? directorCut.GroupName;
            ApplySwitchCamera(stageCamera);
            return;
        }

        // ME3_Blender view_cuts rule: when a node has no director cut yet (or no director track)
        // and carries a BioEvtSysTrackSwitchCamera, the stage camera is live from t = 0.
        if (directorCut is null
            && activeDialogueSegmentRuntime?.SwitchCameraTracks is { Count: > 0 } switchTracks
            && DialoguePreviewTracks.IsStageCameraLiveBeforeFirstCut(activeDialogueSegmentRuntime.DirectorCutTimes, time))
        {
            foreach (DialoguePreviewTracks.SwitchCameraTrackData switchTrack in switchTracks)
            {
                if (switchTrack.GetActiveKey(time, queued: false) is { } key
                    && TryResolveStageCameraByTag(key.StageCameraTag, out ResolvedSwitchCamera fallbackStageCam))
                {
                    activeCameraHudName = key.StageCameraTag;
                    ApplySwitchCamera(fallbackStageCam);
                    return;
                }
            }
        }

        // Camera_World AnimControl boom camera support (ME3_Blender cutscene_builder).
        if (directorCut?.Camera is null && !string.IsNullOrWhiteSpace(directorCut?.GroupName)
            && TryEvaluateCameraBoomAtTime(directorCut.GroupName, time, out CameraOrigin boomOrigin))
        {
            const float degreesToRadians = 0.017453292519943295f;
            activeCameraHudName = directorCut.GroupName;
            ApplyViewportCameraOrigin(boomOrigin);
            RenderContext.Camera.FOV = (directorCut.FallbackFovDegrees ?? dialoguePreviewInitialCameraFovDegrees)
                                       * degreesToRadians;
            return;
        }

        if (directorCut?.Camera is null && directorCut?.FallbackOrigin is { } fallbackOrigin)
        {
            const float degreesToRadians = 0.017453292519943295f;
            activeCameraHudName = directorCut.GroupName ?? directorCut.CameraActorTag ?? string.Empty;
            ApplyViewportCameraOrigin(fallbackOrigin);
            RenderContext.Camera.FOV = (directorCut.FallbackFovDegrees ?? dialoguePreviewInitialCameraFovDegrees)
                                       * degreesToRadians;
            return;
        }

        TrackMovePlaybackOption activeCam = directorCut?.Camera ?? GetPlaybackCameraOption(time);
        activeCameraHudName = directorCut?.GroupName ?? activeCam?.TabDisplayName ?? activeCam?.DisplayName ?? string.Empty;
        ApplyViewportCameraAtTime(activeCam, time);
    }

    private bool TryResolveQueuedSwitchCameraAtSegmentEnd(float time, out ResolvedSwitchCamera camera)
    {
        camera = null;
        if (activeDialogueSegmentRuntime?.Segment is not { } segment
            || time < segment.Duration - DialoguePreviewTracks.TimeEpsilon)
        {
            return false;
        }

        if (activeDialogueSegmentRuntime.SwitchCameraTracks is { Count: > 0 } cachedTracks)
        {
            foreach (DialoguePreviewTracks.SwitchCameraTrackData track in cachedTracks)
            {
                if (track.GetActiveKey(time, queued: true) is { } key
                    && TryResolveStageCameraByTag(key.StageCameraTag, out ResolvedSwitchCamera queuedCamera))
                {
                    activeCameraHudName = key.StageCameraTag;
                    camera = queuedCamera;
                }
            }
            return camera is not null;
        }

        foreach (ExportEntry interpData in GetDialogueNodeInterpDatas(segment.Node))
        {
            ExportEntry switchCameraTrack = FindSwitchCameraTrack(interpData);
            if (TryResolveSwitchCamera(switchCameraTrack, time, useForNextCamera: true,
                    out ResolvedSwitchCamera queuedCamera))
            {
                camera = queuedCamera;
            }
        }
        return camera is not null;
    }

    private void ApplySwitchCamera(ResolvedSwitchCamera camera)
    {
        const float degreesToRadians = 0.017453292519943295f;
        ApplyViewportCameraOrigin(camera.Origin);
        RenderContext.Camera.FOV = camera.FovDegrees * degreesToRadians;
    }

    private void UpdateAdditionalCameraPlayback(float time)
    {
        playbackCurrentTime = time;
    }

    private void ApplyCameraAtTime(float time)
    {
        ApplyPlaybackViewportCameraAtTime(time);
        RenderContext.Camera.FocusDepth = 0f;
        UpdateAdditionalCameraPlayback(time);
        if (ShouldRefreshPlaybackUi(ref lastPlaybackUiRefreshTimestamp,
                force: !isPlayingMove && !isPlayingDialogueTimeline))
        {
            PlaybackKeyframeStatus = GetPlaybackKeyframeStatus(time);
            string playbackMode = playDirectorMulticam ? "director multicam" : "camera";
            SceneStatus = $"Playing {playbackMode} at InVal {time:0.###} / {playbackEndTime:0.###}; {levelPaths.Count} level backdrop file(s).";
            UpdateCameraPositionText();
            UpdateCameraRotationText();
        }
        SceneViewer.MarkRenderDirty();
    }

    private void ApplyActorsAtTime(float time)
    {
        if (playbackActors.Count == 0)
        {
            return;
        }
        bool refreshPlaybackUi = ShouldRefreshPlaybackUi(ref lastPlaybackUiRefreshTimestamp,
            force: !isPlayingMove && !isPlayingDialogueTimeline);

        Dictionary<PreviewActorPlaybackState, CameraOrigin> resolvedOrigins = resolvedActorOriginsScratch;
        Dictionary<PreviewActorConfiguration, CameraOrigin> actorOrigins = actorOriginsScratch;
        Dictionary<PreviewActorConfiguration, CameraOrigin> finalActorOrigins = finalActorOriginsScratch;
        resolvedOrigins.Clear();
        actorOrigins.Clear();
        finalActorOrigins.Clear();
        foreach (PreviewActorPlaybackState state in playbackActors)
        {
            Vector3 extractedRootMotion = Vector3.Zero;
            if (previewActorAnimationStates.TryGetValue(state.Actor, out PreviewActorAnimationState animationState))
            {
                // FaceFX can remain active after the body player has been cleared. Restore the
                // authored gesture timeline before evaluating both its pose and extracted motion.
                if (previewActorGestureAssignments.TryGetValue(state.Actor, out GestureTrackOption assignedGesture)
                    && (assignedGesture.Timeline.Count > 0 || assignedGesture.StartingPose is not null)
                    && (!animationState.HasGestureTimeline
                        || !ReferenceEquals(animationState.AppliedGesture, assignedGesture)))
                {
                    ApplyAssignedGestureToActor(state.Actor, activeDialogueSegmentRuntime?.Segment.Duration);
                }
                if (animationState.HasTimeline)
                {
                    extractedRootMotion = state.TrackMove?.Model?.Keyframes is { Count: > 0 } movementKeys
                        ? animationState.EvaluateExtractedRootMotionDelta(movementKeys[^1].Time, time)
                        : animationState.EvaluateExtractedRootMotion(time);
                    float rootMotionYawOffset = activeDialogueSegmentRuntime?.ActorRootMotionYawOffsets
                        .GetValueOrDefault(state.Actor.ActorTag) ?? 0f;
                    extractedRootMotion = RotateDialogueGestureRootMotion(extractedRootMotion,
                        rootMotionYawOffset);
                }
            }

            if (state.TrackMove?.Model?.Keyframes is { Count: > 0 } actorKeys)
            {
                float actorTrackTime = Math.Clamp(time, actorKeys[0].Time, actorKeys[^1].Time);
                CameraOrigin trackOrigin = EvaluateTrackMove(state.TrackMove, actorTrackTime);
                resolvedOrigins[state] = ApplyDialogueGestureRootMotion(
                    ResolveActorTrackOrigin(state, trackOrigin), extractedRootMotion);
            }
            else
            {
                resolvedOrigins[state] = ApplyDialogueGestureRootMotion(state.OriginalOrigin,
                    extractedRootMotion);
            }
            float rootMotionFacingYawOffset = activeDialogueSegmentRuntime?.ActorRootMotionFacingYawOffsets
                .GetValueOrDefault(state.Actor.ActorTag) ?? 0f;
            resolvedOrigins[state] = ApplyDialogueGestureRootMotionFacing(resolvedOrigins[state],
                rootMotionFacingYawOffset);
            actorOrigins[state.Actor] = resolvedOrigins[state];
        }
        foreach (PreviewActorPlaybackState state in playbackActors)
        {
            CameraOrigin origin = ApplyTrackLookAtRotation(state.TrackMove, resolvedOrigins[state], time, resolvedOrigins);
            finalActorOrigins[state.Actor] = ApplyActorDirectionTracks(state.Actor, time, origin, actorOrigins,
                state.TrackMove?.TrackMove is not null,
                previewActorAnimationStates.GetValueOrDefault(state.Actor));
        }
        foreach (PreviewActorPlaybackState state in playbackActors)
        {
            state.Actor.Origin = finalActorOrigins[state.Actor];
            if (refreshPlaybackUi && ReferenceEquals(selectedPreviewActor, state.Actor))
            {
                updatingPreviewActorControls = true;
                SetPreviewActorOriginFields(state.Actor.Origin);
                UpdatePreviewActorRotationDialIndicator();
                updatingPreviewActorControls = false;
            }
            if (previewActorAnimationStates.TryGetValue(state.Actor, out PreviewActorAnimationState animationState))
            {
                ApplyPreviewActorLookAt(state.Actor, time, finalActorOrigins, animationState);
            }
        }
        ApplyActorPlaybackCameraAtTime(time);
        if (refreshPlaybackUi)
        {
            UpdateCameraPositionText();
            UpdateCameraRotationText();
            PlaybackKeyframeStatus = GetPlaybackKeyframeStatus(time);
            string cameraMode = playDirectorMulticam
                ? " with director multicam"
                : playExtraTrackMove ? " with extra camera" : string.Empty;
            SceneStatus = $"Playing {playbackActors.Count} actor(s){cameraMode} at InVal {time:0.###} / {playbackEndTime:0.###}; {levelPaths.Count} level backdrop file(s).";
        }
        SceneViewer.MarkRenderDirty();
    }

    private void ApplyPreviewActorLookAt(PreviewActorConfiguration actor, float time,
        IReadOnlyDictionary<PreviewActorConfiguration, CameraOrigin> actorOrigins,
        PreviewActorAnimationState animationState)
    {
        string inheritedTarget = activeDialogueSegmentRuntime?.StartLookAtTargets
            .GetValueOrDefault(actor.ActorTag);
        string targetTag = ResolveDialogueLookAtTarget(
            activeDialogueSegmentRuntime?.DirectionTracks ?? actorDirectionTracks,
            actor.ActorTag, time, inheritedTarget);
        Vector3? targetWorld = null;
        if (!string.IsNullOrWhiteSpace(targetTag))
        {
            PreviewActorConfiguration targetActor = actorOrigins.Keys.FirstOrDefault(candidate =>
                !ReferenceEquals(candidate, actor) && ActorTagMatches(targetTag, candidate.ActorTag));
            if (targetActor is not null)
            {
                CameraOrigin targetOrigin = actorOrigins[targetActor];
                targetWorld = previewActorAnimationStates.TryGetValue(targetActor,
                    out PreviewActorAnimationState targetAnimationState)
                    ? targetAnimationState.GetLookAtAnchorWorld(targetOrigin)
                    : targetOrigin.Location + new Vector3(0, 0, 72);
            }
            else if (dialogueLookAtTargets.TryGetValue(targetTag, out CameraOrigin targetOrigin))
            {
                targetWorld = targetOrigin.Location;
            }
        }
        animationState.SetLookAtTargetWorld(targetWorld, actorOrigins[actor]);
    }

    private CameraOrigin ApplyTrackLookAtRotation(TrackMovePlaybackOption trackMove, CameraOrigin origin, float time,
        IReadOnlyDictionary<PreviewActorPlaybackState, CameraOrigin> resolvedActorOrigins)
    {
        if (trackMove?.DisableMovement == true
            || trackMove?.RotationMode != EInterpTrackMoveRotMode.IMR_LookAtGroup
            || string.IsNullOrWhiteSpace(trackMove.LookAtGroupName))
        {
            return origin;
        }

        CameraOrigin? target = null;
        if (resolvedActorOrigins is not null)
        {
            KeyValuePair<PreviewActorPlaybackState, CameraOrigin> targetPair = resolvedActorOrigins
                .FirstOrDefault(pair => string.Equals(GetInterpGroupName(pair.Key.TrackMove?.Group),
                    trackMove.LookAtGroupName, StringComparison.OrdinalIgnoreCase));
            if (targetPair.Key is not null)
            {
                target = targetPair.Value;
            }
        }
        if (target is null)
        {
            PreviewActorConfiguration trackedActor = previewActors.FirstOrDefault(actor =>
                previewActorTrackAssignments.TryGetValue(actor, out TrackMovePlaybackOption assignment)
                && string.Equals(GetInterpGroupName(assignment.Group), trackMove.LookAtGroupName,
                    StringComparison.OrdinalIgnoreCase));
            target = trackedActor?.Origin;
        }
        if (target is null)
        {
            TrackMovePlaybackOption targetTrack = availableTrackMoves.FirstOrDefault(option =>
                string.Equals(GetInterpGroupName(option.Group), trackMove.LookAtGroupName,
                    StringComparison.OrdinalIgnoreCase));
            if (targetTrack is not null)
            {
                target = ResolveCameraTrackOrigin(targetTrack, EvaluateTrackMove(targetTrack, time));
            }
        }
        if (target is null)
        {
            PreviewActorConfiguration targetActor = previewActors.FirstOrDefault(actor =>
                string.Equals(actor.ActorTag, trackMove.LookAtGroupName, StringComparison.OrdinalIgnoreCase));
            target = targetActor?.Origin;
        }

        Vector3 direction = target?.Location - origin.Location ?? Vector3.Zero;
        return direction.LengthSquared() > 0.0001f
            ? new CameraOrigin(origin.Location, Rotator.FromDirectionVector(direction).GetDegreesVector())
            : origin;
    }

    private void ApplyActorPlaybackCameraAtTime(float time)
    {
        if (playDirectorMulticam)
        {
            ApplyPlaybackViewportCameraAtTime(time);
        }
        else if (playExtraTrackMove && selectedExtraTrackMove?.Model is not null)
        {
            ApplyViewportCameraAtTime(selectedExtraTrackMove, time);
        }
        else
        {
            return;
        }

        RenderContext.Camera.FocusDepth = 0f;
    }

    private string GetPlaybackKeyframeStatus(float time)
    {
        int keyframeCount = ActiveModel.Keyframes.Count;
        if (keyframeCount == 0)
        {
            return "Not playing";
        }

        int currentIndex = 0;
        for (int i = 1; i < keyframeCount; i++)
        {
            if (ActiveModel.Keyframes[i].Time > time)
            {
                break;
            }

            currentIndex = i;
        }

        CurveEditor3DKeyframe currentKeyframe = ActiveModel.Keyframes[currentIndex];
        return $"Keyframe {currentIndex + 1} of {keyframeCount} (InVal {currentKeyframe.Time:0.###})";
    }

    private void StopPlayback(bool restoreStatus = true)
    {
        if (!isPlayingMove)
        {
            return;
        }

        isPlayingMove = false;
        bool stoppedActorPlayback = isPlayingActor;
        isPlayingActor = false;
        playbackElapsed = 0f;
        PlaybackKeyframeStatus = "Not playing";
        RenderContext.ForceContinuousRendering = false;
        if (playMoveButton is not null)
        {
            playMoveButton.Content = "Play";
        }
        if (playActorButton is not null)
        {
            playActorButton.Content = "Play Actors on Tracks";
        }
        if (stoppedActorPlayback)
        {
            DialoguePreviewSoundpanel.StopPlaying();
            FaceOnlyVoSoundpanel.StopPlaying();
            if (activeFaceOnlyVoEvent is not null)
            {
                EndActiveFaceOnlyVo();
            }
            else
            {
                dialoguePreviewAudioStarted = false;
            }
            RestorePlaybackActorOrigins();
        }
        playbackActors.Clear();
        if (previewActorWidgetActive && selectedPreviewActor is not null)
        {
            previewActorWidgetTarget.SetTransform(selectedPreviewActor.Origin);
        }
        RenderContext.TransformWidget.Attach = CameraFramingMode
            ? null
            : previewActorWidgetActive ? previewActorWidgetTarget : SelectedKeyframe;
        if (restoreStatus)
        {
            SceneStatus = $"{ActiveModel.Keyframes.Count} trajectory keyframe(s); {levelPaths.Count} level backdrop file(s).";
        }
        SceneViewer?.MarkRenderDirty();
    }

    private void RestorePlaybackActorOrigins()
    {
        foreach (PreviewActorPlaybackState state in playbackActors)
        {
            state.Actor.Origin = state.OriginalOrigin;
            ApplyAssignedGestureToActor(state.Actor);
            if (ReferenceEquals(selectedPreviewActor, state.Actor))
            {
                updatingPreviewActorControls = true;
                SetPreviewActorOriginFields(state.OriginalOrigin);
                UpdatePreviewActorRotationDialIndicator();
                updatingPreviewActorControls = false;
            }
        }
    }

    private void UpdatePlaybackButton()
    {
        if (playMoveButton is not null)
        {
            playMoveButton.IsEnabled = ActiveModel.Keyframes.Count > 0;
            if (!isPlayingMove)
            {
                playMoveButton.Content = "Play";
            }
        }
        if (playActorButton is not null)
        {
            playActorButton.IsEnabled = previewActors.Any(actor =>
                previewActorTrackAssignments.TryGetValue(actor, out TrackMovePlaybackOption trackMove)
                && trackMove.Model?.Keyframes.Count > 0);
            if (!isPlayingMove)
            {
                playActorButton.Content = "Play Actors on Tracks";
            }
        }
    }

    private void ExtraTrackMove_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (updatingMulticamControls)
        {
            return;
        }

        selectedExtraTrackMove = ExtraTrackMoveComboBox.SelectedItem as TrackMovePlaybackOption ?? TrackMovePlaybackOption.None;
        playExtraTrackMove = ExtraTrackMoveCheckBox.IsChecked == true && selectedExtraTrackMove.TrackMove is not null;
        RefreshKeyframeTrackMoveTabs();
        SceneViewer?.MarkRenderDirty();
    }

    private void CharacterTrackMoveTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!updatingKeyframeTrackTabs && SelectedPreviewEditorCategory == "Characters")
        {
            PauseDialogueTimelineForTrackEditing();
            ActivateSelectedTrackMove();
        }
    }

    private void CameraTrackMoveTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!updatingKeyframeTrackTabs && SelectedPreviewEditorCategory == "Cameras")
        {
            PauseDialogueTimelineForTrackEditing();
            ActivateSelectedTrackMove();
        }
    }

    private void CreateCameraFovTrack_Click(object sender, RoutedEventArgs e)
    {
        if (CameraTrackMoveTabs.SelectedItem is not TrackMovePlaybackOption
            {
                Group: { ClassName: "InterpGroup" } group,
                FovModel: null
            } selectedCamera)
        {
            return;
        }

        StopPlayback();
        try
        {
            ExportEntry fovTrack = MatineeHelper.AddNewTrackToGroup(group, "InterpTrackFloatProp");
            // Match MatineeHelper's existing Camera preset serialization exactly.
            fovTrack.WriteProperty(new InterpCurveFloat().ToStructProperty(fovTrack.Game, "FloatTrack"));
            fovTrack.WriteProperty(new StrProperty("FOVAngle", "TrackTitle"));
            fovTrack.WriteProperty(new NameProperty("FOVAngle", "PropertyName"));

            var fovModel = new CurveEditor3DFovModel
            {
                AutoCommit = selectedCamera.Model?.AutoCommit ?? true,
            };
            fovModel.Load(fovTrack);
            fovModel.Changed += FovModel_Changed;
            foreach (TrackMovePlaybackOption option in availableTrackMoves.Where(option =>
                         IsSameExport(option.Group, group)))
            {
                option.FovModel = fovModel;
            }

            MarkActiveDialoguePackageEdit(fovTrack);
            ActivateSelectedTrackMove();
            SceneStatus = $"Created {fovTrack.UIndex}: FOVAngle (InterpTrackFloatProp) in {GetInterpGroupName(group)}.";
        }
        catch (Exception exception)
        {
            MessageBox.Show(Window.GetWindow(this), $"Unable to create the FOV track: {exception.Message}",
                "Create FOV Track", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void CameraPreset_Click(object sender, RoutedEventArgs e)
    {
        if (CameraTrackMoveTabs.SelectedItem is not TrackMovePlaybackOption
            {
                TrackMove: { ClassName: "InterpTrackMove" } trackMove,
                Model: { } trackModel
            })
        {
            return;
        }

        StopPlayback();
        float selectedTime = SelectedKeyframe?.Time ?? trackModel.Keyframes.FirstOrDefault()?.Time ?? 0f;
        if (!trackModel.AutoCommit && trackModel.HasPendingChanges)
        {
            // The preset dialog uses the serialized TrackMove. Materialize this node's existing
            // working-memory curve first so applying a preset cannot discard right-column edits.
            trackModel.CommitChanges();
        }

        CameraActorAnchorContext actorAnchorContext = ActiveDialogueActorConfiguration is { } configuration
            ? new CameraActorAnchorContext(configuration.Conversation, configuration.Node,
                previewActors.Select(actor => actor.ActorTag).ToArray())
            : null;
        bool applied = CameraPresetDialog.GenerateForTrack(
            Window.GetWindow(this),
            trackMove,
            selectedTime,
            GetCameraPresetViewportOrigin,
            PreviewCameraPreset,
            actorAnchorContext);
        if (!applied)
        {
            UpdateDialogueNodeCommitButton();
            return;
        }

        trackModel.Load(trackMove);
        MarkActiveDialoguePackageEdit(trackMove);
        if (isDialogueConversationPreview)
        {
            BuildDialogueRuntimeActorSnapshots();
        }
        ActivateSelectedTrackMove();
        SelectedKeyframe = trackModel.Keyframes.MinBy(keyframe => MathF.Abs(keyframe.Time - selectedTime));
        SceneStatus = $"Applied a camera preset to {trackMove.InstancedFullPath}.";
    }

    private void MarkActiveDialoguePackageEdit(ExportEntry changedExport)
    {
        if (!isDialogueConversationPreview || activeDialogueTimelineSegment is null)
        {
            return;
        }

        MarkDialogueWorkingPackageNodeDirty(activeDialogueTimelineSegment, changedExport?.UIndex);
        if (activeDialogueSegmentRuntime is not null)
        {
            activeDialogueSegmentRuntime.HasPendingPackageChanges = true;
        }
        PauseDialogueTimeline();
        UpdateDialogueNodeCommitButton();
        ScheduleDialogueWorkingMemoryCapture();
    }

    private CameraOrigin? GetCameraPresetViewportOrigin()
    {
        const float radiansToDegrees = 180f / MathF.PI;
        return new CameraOrigin(RenderContext.Camera.Position,
            new Vector3(RenderContext.Camera.Roll, RenderContext.Camera.Pitch, RenderContext.Camera.Yaw)
            * radiansToDegrees);
    }

    private void PreviewCameraPreset(GeneratedCameraKey key)
    {
        const float degreesToRadians = MathF.PI / 180f;
        RenderContext.Camera.Position = key.Location;
        RenderContext.Camera.Roll = key.Rotation.X * degreesToRadians;
        RenderContext.Camera.Pitch = key.Rotation.Y * degreesToRadians;
        RenderContext.Camera.Yaw = key.Rotation.Z * degreesToRadians;
        UpdateCameraPositionText();
        UpdateCameraRotationText();
        SceneViewer?.MarkRenderDirty();
    }

    private void PreviewEditorCategoryTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ActorEditorTabContent is null)
        {
            return;
        }

        string category = SelectedPreviewEditorCategory;
        ActorEditorTabContent.Visibility = category == "Actors" ? Visibility.Visible : Visibility.Collapsed;
        CharacterMovementTabContent.Visibility = category == "Characters"
            ? Visibility.Visible
            : Visibility.Collapsed;
        StageCameraTabContent.Visibility = category == "StageCamera"
            ? Visibility.Visible
            : Visibility.Collapsed;
        CameraMovementTabContent.Visibility = category == "Cameras"
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (category is "Characters" or "StageCamera" or "Cameras")
        {
            PauseDialogueTimelineForTrackEditing();
        }
        ActivateSelectedTrackMove();
        if (category == "Actors")
        {
            SelectPreviewActor(PreviewActorListBox.SelectedIndex);
        }
        else if (category == "StageCamera")
        {
            PreviewActiveDialogueStageCamera();
        }
    }

    private void SelectedTrackKeyVisibility_Changed(object sender, RoutedEventArgs e)
    {
        if (updatingTrackKeyVisibilityControls || ActiveTrackMoveOption?.TrackMove is not { } trackMove)
        {
            return;
        }

        bool enabled = sender switch
        {
            CheckBox checkBox => checkBox.IsChecked == true,
            _ => false,
        };
        string key = GetTrackMoveEditingKey(trackMove);
        if (enabled)
        {
            tracksWithVisibleKeys.Add(key);
        }
        else
        {
            tracksWithVisibleKeys.Remove(key);
        }
        SceneViewer?.MarkRenderDirty();
    }

    private void PauseDialogueTimelineForTrackEditing()
    {
        if (ShouldPauseDialogueTimelineForTrackEditing(isPlayingDialogueTimeline,
                suppressDialogueCacheEditTracking))
        {
            PauseDialogueTimeline();
        }
    }

    internal static bool ShouldPauseDialogueTimelineForTrackEditing(bool isPlayingDialogueTimeline,
        bool suppressDialogueCacheEditTracking) =>
        isPlayingDialogueTimeline && !suppressDialogueCacheEditTracking;

    private static string GetTrackMoveEditingKey(ExportEntry trackMove) => trackMove is null
        ? string.Empty
        : $"{trackMove.FileRef?.FilePath}|{trackMove.UIndex}";

    private void SynchronizeTrackKeyframeEditingControls()
    {
        updatingTrackKeyVisibilityControls = true;
        try
        {
            if (CharacterTrackKeyVisibilityCheckBox is not null)
            {
                TrackMovePlaybackOption character =
                    CharacterTrackMoveTabs.SelectedItem as TrackMovePlaybackOption;
                CharacterTrackKeyVisibilityCheckBox.IsEnabled = character?.TrackMove is not null;
                CharacterTrackKeyVisibilityCheckBox.IsChecked = character?.TrackMove is { } characterTrack
                    && tracksWithVisibleKeys.Contains(GetTrackMoveEditingKey(characterTrack));
            }
            if (CameraTrackKeyVisibilityCheckBox is not null)
            {
                TrackMovePlaybackOption camera = CameraTrackMoveTabs.SelectedItem as TrackMovePlaybackOption;
                CameraTrackKeyVisibilityCheckBox.IsEnabled = camera?.TrackMove is not null;
                CameraTrackKeyVisibilityCheckBox.IsChecked = camera?.TrackMove is { } cameraTrack
                    && tracksWithVisibleKeys.Contains(GetTrackMoveEditingKey(cameraTrack));
                CreateCameraFovTrackButton.IsEnabled = camera is
                {
                    Group.ClassName: "InterpGroup",
                    FovModel: null
                };
                CameraPresetButton.IsEnabled = camera?.TrackMove?.ClassName == "InterpTrackMove";
            }
        }
        finally
        {
            updatingTrackKeyVisibilityControls = false;
        }
    }

    private void ActivateSelectedTrackMove()
    {
        StopPlayback(false);
        UnregisterKeyframes();
        SynchronizeTrackKeyframeEditingControls();
        KeyframeEditorPanel.Visibility = IsTrackEditorCategorySelected && ActiveTrackMoveOption?.TrackMove is not null
            ? Visibility.Visible
            : Visibility.Collapsed;
        CameraPlaybackPanel.Visibility = SelectedPreviewEditorCategory == "Cameras"
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (!IsTrackEditorCategorySelected || ActiveTrackMoveOption?.TrackMove is null)
        {
            KeyframeList.ItemsSource = null;
            FovKeyframeList.ItemsSource = null;
            FovTrackPanel.Visibility = Visibility.Collapsed;
            SelectedFovKeyframe = null;
            SelectedKeyframe = null;
            RenderContext.TransformWidget.Attach = null;
            SceneViewer?.MarkRenderDirty();
            return;
        }

        trajectorySamplesDirty = true;
        foreach (CurveEditor3DKeyframe keyframe in ActiveModel.Keyframes)
        {
            keyframe.SetCoordinateBasis(ActiveTrackCoordinateBasis);
        }
        KeyframeList.ItemsSource = ActiveModel.Keyframes;
        FovKeyframeList.ItemsSource = ActiveFovModel?.Keyframes;
        FovTrackPanel.Visibility = SelectedPreviewEditorCategory == "Cameras" && ActiveFovModel is not null
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (ActiveFovModel?.Export is { } fovExport)
        {
            string title = fovExport.GetProperty<StrProperty>("TrackTitle")?.Value ?? fovExport.ObjectName.Instanced;
            FovTrackNameTextBlock.Text = $"{fovExport.UIndex}: {title}";
            FovTrackNameTextBlock.ToolTip = fovExport.InstancedFullPath;
        }
        RegisterKeyframes();
        SelectedFovKeyframe = null;
        SelectedKeyframe = ActiveModel.Keyframes.FirstOrDefault();
        UpdatePlaybackButton();
        SceneStatus = $"{ActiveModel.Keyframes.Count} trajectory keyframe(s); {levelPaths.Count} level backdrop file(s).";
        SceneViewer?.MarkRenderDirty();
    }

    private void DirectorTrack_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (updatingMulticamControls)
        {
            return;
        }

        selectedDirectorPlayback = DirectorTrackComboBox.SelectedItem as DirectorPlaybackOption ?? DirectorPlaybackOption.None;
        playDirectorMulticam = DirectorMulticamCheckBox.IsChecked == true && selectedDirectorPlayback.Cuts.Count > 0;
        RefreshKeyframeTrackMoveTabs();
        SceneViewer?.MarkRenderDirty();
    }

    private void MulticamPlaybackOption_Changed(object sender, RoutedEventArgs e)
    {
        if (updatingMulticamControls)
        {
            return;
        }

        playExtraTrackMove = ExtraTrackMoveCheckBox.IsChecked == true && selectedExtraTrackMove?.TrackMove is not null;
        playDirectorMulticam = DirectorMulticamCheckBox.IsChecked == true && selectedDirectorPlayback?.Cuts.Count > 0;
        SceneViewer?.MarkRenderDirty();
    }

    private void Model_Changed()
    {
        if (isDialogueConversationPreview && !suppressDialogueCacheEditTracking)
        {
            PauseDialogueTimeline();
            UpdateDialogueNodeCommitButton();
            ScheduleDialogueWorkingMemoryCapture();
        }
        StopPlayback();
        suppressTrackVisualizationForCameraPreview = false;
        UpdatePlaybackButton();
        trajectorySamplesDirty = true;
        RefreshKeyframePanel();
        if (CameraFramingMode && SelectedKeyframe is not null)
        {
            PreviewSelectedCameraTrackValue();
        }
        SceneViewer?.MarkRenderDirty();
    }

    private void FovModel_Changed()
    {
        if (isDialogueConversationPreview && !suppressDialogueCacheEditTracking)
        {
            PauseDialogueTimeline();
            UpdateDialogueNodeCommitButton();
            ScheduleDialogueWorkingMemoryCapture();
        }
        StopPlayback();
        suppressTrackVisualizationForCameraPreview = false;
        if (CameraFramingMode && SelectedFovKeyframe is not null)
        {
            PreviewSelectedCameraTrackValue();
        }
        RefreshFovKeyframePanel();
        SceneViewer?.MarkRenderDirty();
    }

    private void RenderScene(object sender, EventArgs e) => RenderSceneUnified(sender, e);

    private long ComputeBackdropSceneKey()
    {
        var hash = new HashCode();
        hash.Add(ShowVolumes);
        hash.Add(ShowVolumetrics);
        hash.Add((int)RenderContext.RenderFlags);
        hash.Add(RenderContext.BackgroundColor);
        hash.Add(RenderContext.UseSrgbColorManagement);
        hash.Add(RenderContext.StaticSceneRevision);
        hash.Add(RenderContext.DrawList_3D.Count);
        foreach ((ActorProxy actor, _, BoxSphereBounds bounds) in visibleBackdropActors)
        {
            hash.Add(RuntimeHelpers.GetHashCode(actor));
            hash.Add(actor.HitID);
            hash.Add(bounds.Origin);
            hash.Add(bounds.BoxExtent);
            hash.Add(bounds.SphereRadius);
        }
        return hash.ToHashCode();
    }

    internal static bool ShouldDrawTrackVisualization(bool trackPlaybackActive, bool cameraFramingMode,
        bool suppressForCameraPreview, bool showSelectedTrackKeys) =>
        !cameraFramingMode
        && !suppressForCameraPreview
        && (!trackPlaybackActive || showSelectedTrackKeys);

    private void RenderPreviewActors()
    {
        bool previousCameraRelative = RenderContext.UseCameraRelativeNativeRendering;
        RenderContext.UseCameraRelativeNativeRendering = true;
        try
        {
            int actorCount = Math.Min(previewActorModels.Count, previewActors.Count);
            for (int actorIndex = 0; actorIndex < actorCount; actorIndex++)
            {
                ActorModelSet actorModels = previewActorModels[actorIndex];
                if (actorModels is null)
                {
                    continue;
                }
                UpdatePreviewActorSkinning(previewActors[actorIndex]);
                foreach (ActorModelSet.Component component in actorModels.Components)
                {
                    ModelPreview<LEVertex> actorModel = component.Model;
                    actorModel.UpdateLocalToWorld(CreatePreviewActorTransform(previewActors[actorIndex].Origin,
                        component.LocalTransform));
                    actorModel.Render(RenderPass.Base, RenderContext, 0);
                    actorModel.Render(RenderPass.Hair, RenderContext, 0);
                    actorModel.Render(RenderPass.Lighting, RenderContext, 0);
                    RenderContext.EndLightingPass();
                    actorModel.Render(RenderPass.Translucent, RenderContext, 0);
                }
            }
        }
        finally
        {
            RenderContext.UseCameraRelativeNativeRendering = previousCameraRelative;
        }
    }

    private static Matrix4x4 CreatePreviewActorTransform(CameraOrigin transform)
    {
        return Matrix4x4.CreateTranslation(0, 0, PreviewBodyMeshRelativeZ)
               * Rotator.FromDegreesVector(transform.Rotation).ToRotationMatrix()
               * Matrix4x4.CreateTranslation(transform.Location);
    }

    private static Matrix4x4 CreatePreviewActorTransform(CameraOrigin transform,
        Matrix4x4? componentLocalTransform)
    {
        return (componentLocalTransform ?? Matrix4x4.CreateTranslation(0, 0, PreviewBodyMeshRelativeZ))
               * Rotator.FromDegreesVector(transform.Rotation).ToRotationMatrix()
               * Matrix4x4.CreateTranslation(transform.Location);
    }

    private void DrawTrajectory(CurveEditor3DModel activeModel, bool drawKeyframes)
    {
        IReadOnlyList<Vector3> samples = GetTrajectorySamples(activeModel);
        CameraOrigin? coordinateBasis = ActiveTrackCoordinateBasis;
        Vector3 ToDisplayLocation(Vector3 location) => coordinateBasis is { } basis
            ? InterpTrackMoveTransform.ToWorld(basis, new CameraOrigin(location, Vector3.Zero)).Location
            : location;
        Vector4 pathColor = new(1f, 0.65f, 0.05f, 1f);
        for (int i = 1; i < samples.Count; i++)
        {
            RenderContext.Primitives.AddLine(ToDisplayLocation(samples[i - 1]), ToDisplayLocation(samples[i]),
                pathColor, 0);
        }

        Vector4 connectorColor = new(1f, 0.85f, 0.2f, 1f);
        for (int i = 1; i < activeModel.Keyframes.Count; i++)
        {
            RenderContext.Primitives.AddLine(activeModel.Keyframes[i - 1].DisplayOrigin.Location,
                activeModel.Keyframes[i].DisplayOrigin.Location, connectorColor, 0);
        }

        if (!drawKeyframes)
        {
            return;
        }
        foreach (CurveEditor3DKeyframe keyframe in activeModel.Keyframes)
        {
            DrawKeyframe(keyframe);
        }
    }

    private IReadOnlyList<Vector3> GetTrajectorySamples(CurveEditor3DModel activeModel)
    {
        if (trajectorySamplesDirty)
        {
            trajectorySamples = activeModel.SampleTrajectory();
            trajectorySamplesDirty = false;
        }

        return trajectorySamples;
    }

    private void DrawKeyframe(CurveEditor3DKeyframe keyframe)
    {
        const float cubeHalfSize = 22f;
        const float axisLength = 55f;
        CameraOrigin displayOrigin = keyframe.DisplayOrigin;
        Vector3 position = displayOrigin.Location;
        Vector4 markerColor = keyframe == SelectedKeyframe ? new Vector4(1f, 1f, 1f, 1f) : new Vector4(1f, 0.8f, 0.1f, 1f);
        Quaternion orientation = Rotator.FromDegreesVector(displayOrigin.Rotation).ToQuaternion();
        Matrix4x4 cubeTransform = Matrix4x4.CreateFromQuaternion(orientation) * Matrix4x4.CreateTranslation(position);
        var cube = RenderContext.Primitives.BuildMesh(markerColor, keyframe.HitID, cubeTransform);
        cube.AddVertex(-cubeHalfSize, -cubeHalfSize, -cubeHalfSize);
        cube.AddVertex(cubeHalfSize, -cubeHalfSize, -cubeHalfSize);
        cube.AddVertex(cubeHalfSize, cubeHalfSize, -cubeHalfSize);
        cube.AddVertex(-cubeHalfSize, cubeHalfSize, -cubeHalfSize);
        cube.AddVertex(-cubeHalfSize, -cubeHalfSize, cubeHalfSize);
        cube.AddVertex(cubeHalfSize, -cubeHalfSize, cubeHalfSize);
        cube.AddVertex(cubeHalfSize, cubeHalfSize, cubeHalfSize);
        cube.AddVertex(-cubeHalfSize, cubeHalfSize, cubeHalfSize);
        cube.AddTriangle(0, 2, 1);
        cube.AddTriangle(0, 3, 2);
        cube.AddTriangle(4, 5, 6);
        cube.AddTriangle(4, 6, 7);
        cube.AddTriangle(0, 1, 5);
        cube.AddTriangle(0, 5, 4);
        cube.AddTriangle(1, 2, 6);
        cube.AddTriangle(1, 6, 5);
        cube.AddTriangle(2, 3, 7);
        cube.AddTriangle(2, 7, 6);
        cube.AddTriangle(3, 0, 4);
        cube.AddTriangle(3, 4, 7);

        Vector3 forward = Vector3.Transform(Vector3.UnitX, orientation);
        Vector3 right = Vector3.Transform(Vector3.UnitY, orientation);
        Vector3 up = Vector3.Transform(Vector3.UnitZ, orientation);
        RenderContext.Primitives.AddLine(position, position + forward * axisLength, new Vector4(1f, 0.15f, 0.15f, 1f), keyframe.HitID);
        RenderContext.Primitives.AddLine(position, position + right * axisLength, new Vector4(0.15f, 1f, 0.15f, 1f), keyframe.HitID);
        RenderContext.Primitives.AddLine(position, position + up * axisLength, new Vector4(0.2f, 0.45f, 1f, 1f), keyframe.HitID);
    }

    private void DrawFovKeyframes(TrackMovePlaybackOption trackMove)
    {
        if (trackMove?.FovModel?.Keyframes is not { Count: > 0 } fovKeyframes
            || trackMove.Model is null)
        {
            return;
        }

        foreach (CurveEditor3DFovKeyframe fovKeyframe in fovKeyframes)
        {
            CameraOrigin origin = ResolveCameraTrackOrigin(trackMove,
                EvaluateTrackMove(trackMove, fovKeyframe.Time));
            DrawFovKeyframe(fovKeyframe, origin);
        }
    }

    private void DrawFovKeyframe(CurveEditor3DFovKeyframe keyframe, CameraOrigin origin)
    {
        const float markerRadius = 13f;
        const float frustumDepth = 55f;
        const float degreesToRadians = 0.017453292519943295f;
        Vector4 color = keyframe == SelectedFovKeyframe
            ? new Vector4(1f, 1f, 1f, 1f)
            : new Vector4(0.1f, 0.85f, 1f, 1f);
        Quaternion orientation = Rotator.FromDegreesVector(origin.Rotation).ToQuaternion();
        Vector3 position = origin.Location;
        Vector3 forward = Vector3.Transform(Vector3.UnitX, orientation);
        Vector3 right = Vector3.Transform(Vector3.UnitY, orientation);
        Vector3 up = Vector3.Transform(Vector3.UnitZ, orientation);

        var marker = RenderContext.Primitives.BuildMesh(color, keyframe.HitID,
            Matrix4x4.CreateTranslation(position));
        marker.AddVertex(markerRadius, 0, 0);
        marker.AddVertex(-markerRadius, 0, 0);
        marker.AddVertex(0, markerRadius, 0);
        marker.AddVertex(0, -markerRadius, 0);
        marker.AddVertex(0, 0, markerRadius);
        marker.AddVertex(0, 0, -markerRadius);
        marker.AddTriangle(0, 2, 4);
        marker.AddTriangle(0, 4, 3);
        marker.AddTriangle(0, 3, 5);
        marker.AddTriangle(0, 5, 2);
        marker.AddTriangle(1, 4, 2);
        marker.AddTriangle(1, 3, 4);
        marker.AddTriangle(1, 5, 3);
        marker.AddTriangle(1, 2, 5);

        float clampedFov = Math.Clamp(keyframe.Value, 1f, 179f);
        float halfHeight = Math.Clamp(MathF.Tan(clampedFov * degreesToRadians * 0.5f) * 18f, 8f, 70f);
        float halfWidth = halfHeight * 16f / 9f;
        Vector3 center = position + forward * frustumDepth;
        Vector3 topRight = center + right * halfWidth + up * halfHeight;
        Vector3 topLeft = center - right * halfWidth + up * halfHeight;
        Vector3 bottomRight = center + right * halfWidth - up * halfHeight;
        Vector3 bottomLeft = center - right * halfWidth - up * halfHeight;
        RenderContext.Primitives.AddLine(position, topRight, color, keyframe.HitID);
        RenderContext.Primitives.AddLine(position, topLeft, color, keyframe.HitID);
        RenderContext.Primitives.AddLine(position, bottomRight, color, keyframe.HitID);
        RenderContext.Primitives.AddLine(position, bottomLeft, color, keyframe.HitID);
        RenderContext.Primitives.AddLine(topLeft, topRight, color, keyframe.HitID);
        RenderContext.Primitives.AddLine(topRight, bottomRight, color, keyframe.HitID);
        RenderContext.Primitives.AddLine(bottomRight, bottomLeft, color, keyframe.HitID);
        RenderContext.Primitives.AddLine(bottomLeft, topLeft, color, keyframe.HitID);
    }

    private void RegisterKeyframes()
    {
        registeredKeyframeModel = ActiveModel;
        foreach (CurveEditor3DKeyframe keyframe in registeredKeyframeModel.Keyframes)
        {
            RenderContext.AddHitProxy(keyframe);
        }
        registeredFovModel = ActiveFovModel;
        if (registeredFovModel is not null)
        {
            foreach (CurveEditor3DFovKeyframe keyframe in registeredFovModel.Keyframes)
            {
                RenderContext.AddHitProxy(keyframe);
            }
        }
    }

    private void UnregisterKeyframes()
    {
        if (registeredKeyframeModel is null && registeredFovModel is null)
        {
            return;
        }

        if (registeredKeyframeModel is not null)
        {
            foreach (CurveEditor3DKeyframe keyframe in registeredKeyframeModel.Keyframes)
            {
                RenderContext.RemoveHitProxy(keyframe);
            }
        }
        if (registeredFovModel is not null)
        {
            foreach (CurveEditor3DFovKeyframe keyframe in registeredFovModel.Keyframes)
            {
                RenderContext.RemoveHitProxy(keyframe);
            }
        }
        registeredKeyframeModel = null;
        registeredFovModel = null;
    }

    private async void OpenLevel_Click(object sender, RoutedEventArgs e)
    {
        var dialog = AppDirectories.GetOpenPackageDialog();
        if (DirectoryMemory.ShowDialog(dialog) == true)
        {
            await LoadLevelAsync(dialog.FileName, replace: true).ConfigureAwait(true);
        }
    }

    private async void AddLevel_Click(object sender, RoutedEventArgs e)
    {
        var dialog = AppDirectories.GetOpenPackageDialog();
        if (DirectoryMemory.ShowDialog(dialog) == true)
        {
            await LoadLevelAsync(dialog.FileName, replace: false).ConfigureAwait(true);
        }
    }

    private void UnloadLevel_Click(object sender, RoutedEventArgs e)
    {
        CloseLevels();
        UpdateSessionLevelPaths();
        SceneStatus = $"{ActiveModel.Keyframes.Count} trajectory keyframe(s); {levelPaths.Count} level backdrop file(s).";
    }

    private void RecentLevelsButton_Click(object sender, RoutedEventArgs e)
    {
        RecentLevelsMenu.PlacementTarget = RecentLevelsButton;
        RecentLevelsMenu.IsOpen = true;
    }

    private async void LevelPresets_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new LevelPresetsDialog(CurrentLoadedExport?.Game, levelPaths,
            currentCamera: LevelCameraPreset.FromCamera(RenderContext.Camera))
        {
            Owner = Window.GetWindow(this)
        };
        if (dialog.ShowDialog() != true || dialog.SelectedPreset is not { } preset)
        {
            return;
        }

        List<string> availablePaths = preset.FilePaths.Where(File.Exists).ToList();
        for (int index = 0; index < availablePaths.Count; index++)
        {
            await LoadLevelAsync(availablePaths[index], replace: index == 0).ConfigureAwait(true);
        }
        if (dialogueNodePreview is not null)
        {
            dialogueNodePreview = dialogueNodePreview with { LevelPaths = levelPaths.ToArray() };
            IndexDialoguePreviewCameras();
        }
        if (generatedDialogueActorConfiguration is not null)
        {
            generatedDialogueActorConfiguration = generatedDialogueActorConfiguration with
            {
                LevelPaths = levelPaths.ToArray()
            };
        }
        if (dialog.SelectedCameraPreset is { } cameraPreset)
        {
            ApplyLevelCameraPreset(cameraPreset);
        }
    }

    private void ApplyLevelCameraPreset(LevelCameraPreset cameraPreset)
    {
        // Authored camera playback would replace the selected opening view on its next frame.
        // Leave the preview paused so the user can inspect it, then resume playback explicitly.
        if (isPlayingDialogueTimeline)
        {
            PauseDialogueTimeline();
        }
        StopPlayback(false);
        CameraFramingMode = false;
        cameraPreset.ApplyTo(RenderContext.Camera);
        UpdateCameraPositionText();
        UpdateCameraRotationText();
        SceneViewer.MarkRenderDirty();
    }

    private void RecentLevelsMenu_Opened(object sender, RoutedEventArgs e)
    {
        RecentLevelsMenu.Items.Clear();
        var presetsItem = new MenuItem { Header = "Level presets…" };
        presetsItem.Click += LevelPresets_Click;
        RecentLevelsMenu.Items.Add(presetsItem);
        RecentLevelsMenu.Items.Add(new Separator());
        List<RecentFileSet> recentSets = LoadRecentSets();
        if (recentSets.Count == 0)
        {
            RecentLevelsMenu.Items.Add(new MenuItem { Header = "No recent levels", IsEnabled = false });
            return;
        }

        foreach (RecentFileSet set in recentSets)
        {
            var item = new MenuItem { Header = set.DisplayName.Replace("_", "__"), ToolTip = set.TooltipText, Tag = set };
            item.ContextMenu = FileReferenceMenu.Create(set.FilePaths);
            item.Click += RecentLevel_Click;
            RecentLevelsMenu.Items.Add(item);
        }
    }

    private async void RecentLevel_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: RecentFileSet set })
        {
            return;
        }

        List<string> existingPaths = set.FilePaths.Where(File.Exists).ToList();
        if (existingPaths.Count == 0)
        {
            MessageBox.Show("None of the recent level files exist anymore.");
            return;
        }

        for (int i = 0; i < existingPaths.Count; i++)
        {
            await LoadLevelAsync(existingPaths[i], replace: i == 0).ConfigureAwait(true);
        }
    }

    private async Task LoadLevelAsync(string path, bool replace, bool updateSession = true)
    {
        try
        {
            if (replace)
            {
                CloseLevels();
                if (updateSession)
                {
                    UpdateSessionLevelPaths();
                }
            }

            path = Path.GetFullPath(path);
            if (levelPaths.Contains(path, StringComparer.OrdinalIgnoreCase))
            {
                return;
            }

            SceneStatus = $"Loading {Path.GetFileName(path)}...";
            await Task.Delay(1).ConfigureAwait(true);
            IMEPackage package = MEPackageHandler.OpenMEPackage(path);
            ExportEntry levelExport = package.Exports.FirstOrDefault(export => export.ClassName == "Level");
            if (levelExport is null)
            {
                package.Dispose();
                MessageBox.Show($"{Path.GetFileName(path)} is not a level file.");
                return;
            }

            Level level = levelExport.GetBinaryData<Level>();
            List<ActorProxy> actors;
            using (RenderContext.BeginLoad())
            {
                LoadLevelLighting(package, level);
                actors = LoadActors(level);
                levelPackages.Add(package);
                levelPaths.Add(path);
                levelActors.AddRange(actors);
                RenderContext.LoadActors(actors);
            }
            ApplyEffectiveLightingMode();
            RequestGameShaderPreparation();
            if (updateSession)
            {
                UpdateSessionLevelPaths();
            }
            RecordRecentSet();
            SceneStatus = $"{ActiveModel.Keyframes.Count} trajectory keyframe(s); {levelPaths.Count} level backdrop file(s); {RenderContext.GetLights(out _).Length} light(s).";
            SceneViewer.SetShouldRender(true);
            SceneViewer.MarkRenderDirty();
        }
        catch (Exception exception)
        {
            SceneStatus = $"Failed to load {Path.GetFileName(path)}.";
            MessageBox.Show($"Unable to open level file:\n{exception.Message}");
        }
    }

    private List<ActorProxy> LoadActors(Level level)
    {
        var actors = new List<ActorProxy>();
        IEnumerable<ExportEntry> actorExports = level.Actors.Where(level.Export.FileRef.IsUExport).Select(level.Export.FileRef.GetUExport);
        foreach (ExportEntry actorExport in actorExports)
        {
            if (actorExport.ClassName == "StaticMeshCollectionActor")
            {
                var collection = actorExport.GetBinaryData<StaticMeshCollectionActor>();
                for (int index = 0; index < collection.Components.Count; index++)
                {
                    if (level.Export.FileRef.TryGetUExport(collection.Components[index], out ExportEntry component))
                    {
                        actors.Add(new StaticMeshComponentActorProxy(this, component, collection, index));
                    }
                }
            }
            else if (actorExport.ClassName == "StaticLightCollectionActor")
            {
                var collection = actorExport.GetBinaryData<StaticLightCollectionActor>();
                for (int index = 0; index < collection.Components.Count; index++)
                {
                    if (!level.Export.FileRef.TryGetUExport(collection.Components[index], out ExportEntry lightExport))
                    {
                        continue;
                    }

                    ActorProxy light = GlobalUnrealObjectInfo.IsA(lightExport.ClassName, "SpotLightComponent", lightExport.Game)
                        ? new SpotLightComponentActorProxy(this, lightExport, collection, index)
                        : GlobalUnrealObjectInfo.IsA(lightExport.ClassName, "DirectionalLightComponent", lightExport.Game)
                            ? new DirectionalLightComponentActorProxy(this, lightExport, collection, index)
                            : new PointLightComponentActorProxy(this, lightExport, collection, index);
                    actors.Add(light);
                }
            }
            else if (ActorProxy.Create(this, actorExport) is { } actor)
            {
                actors.Add(actor);
            }
        }

        foreach (ActorProxy actor in actors)
        {
            actor.ResolveAttachment(actors);
        }

        return actors.OrderBy(actor => actor.Export.UIndex).ToList();
    }

    private void CloseLevels()
    {
        UnloadAllLevelLighting();
        RenderContext.UnloadLevel();
        RenderContext.EnableTransformWidget();
        levelActors.Clear();
        foreach (IMEPackage package in levelPackages)
        {
            package.Dispose();
        }
        levelPackages.Clear();
        dialogueResolvedExportCache.Clear();
        levelPaths.Clear();
        dialoguePlacedCameras.Clear();
        dialogueAuthoredCameraDefaults.Clear();
        dialogueLookAtTargets.Clear();

        foreach (CurveEditor3DKeyframe keyframe in ActiveModel.Keyframes)
        {
            keyframe.HitID = 0;
        }
        if (ActiveFovModel is not null)
        {
            foreach (CurveEditor3DFovKeyframe keyframe in ActiveFovModel.Keyframes)
            {
                keyframe.HitID = 0;
            }
        }
        RegisterKeyframes();
        SceneViewer?.MarkRenderDirty();
    }

    private void UpdateSessionLevelPaths()
    {
        lock (sessionLevelPathsLock)
        {
            sessionLevelPaths.Clear();
            sessionLevelPaths.AddRange(levelPaths);
            if (sessionLevelPaths.Count == 0)
            {
                TrackSessionSourcePackage(null);
            }
            else if (CurrentLoadedExport?.FileRef is { } package)
            {
                TrackSessionSourcePackage(package);
            }
        }
    }

    private static void TrackSessionSourcePackage(IMEPackage package)
    {
        if (ReferenceEquals(sessionSourcePackage, package))
        {
            return;
        }

        if (sessionSourcePackage is not null)
        {
            sessionSourcePackage.NoLongerOpenInTools -= SessionSourcePackage_NoLongerOpenInTools;
        }

        sessionSourcePackage = package;
        if (sessionSourcePackage is not null)
        {
            sessionSourcePackage.NoLongerOpenInTools += SessionSourcePackage_NoLongerOpenInTools;
        }
    }

    private static void SessionSourcePackage_NoLongerOpenInTools(UnrealPackageFile sender)
    {
        lock (sessionLevelPathsLock)
        {
            if (!ReferenceEquals(sessionSourcePackage, sender))
            {
                return;
            }

            IMEPackage replacement = MEPackageHandler.PackagesInTools.FirstOrDefault(package =>
                package.Users.Count > 0
                && string.Equals(package.FilePath, sender.FilePath, StringComparison.OrdinalIgnoreCase));
            if (replacement is not null)
            {
                TrackSessionSourcePackage(replacement);
                return;
            }

            TrackSessionSourcePackage(null);
            sessionLevelPaths.Clear();
        }
    }

    private static string RecentSetsFile => Path.Combine(
        Directory.CreateDirectory(Path.Combine(AppDirectories.AppDataFolder, "LevelEditor")).FullName,
        "RECENTSETS");

    private static List<RecentFileSet> LoadRecentSets()
    {
        if (!File.Exists(RecentSetsFile))
        {
            return [];
        }

        try
        {
            List<RecentFileSet> sets = JsonConvert.DeserializeObject<List<RecentFileSet>>(File.ReadAllText(RecentSetsFile)) ?? [];
            foreach (RecentFileSet set in sets)
            {
                set.FilePaths.RemoveAll(path => !File.Exists(path));
                set.ReadOnlyFilePaths.RemoveAll(path => !File.Exists(path));
            }
            return sets.Where(set => set.FilePaths.Count > 0).ToList();
        }
        catch
        {
            return [];
        }
    }

    private void RecordRecentSet()
    {
        if (levelPaths.Count == 0)
        {
            return;
        }

        List<RecentFileSet> sets = LoadRecentSets();
        sets.RemoveAll(set => set.FilePaths.Count > 0 && set.FilePaths[0].Equals(levelPaths[0], StringComparison.OrdinalIgnoreCase));
        sets.Insert(0, new RecentFileSet
        {
            Game = levelPackages[0].Game,
            FilePaths = [.. levelPaths],
            ReadOnlyFilePaths = []
        });
        if (sets.Count > 10)
        {
            sets.RemoveRange(10, sets.Count - 10);
        }
        File.WriteAllText(RecentSetsFile, JsonConvert.SerializeObject(sets, Formatting.Indented));
    }

    private void LoadPreviewActorModel(int actorIndex, PreviewActorModelComponent component, ExportEntry skeletalMeshExport)
        => LoadPreviewActorModel(actorIndex, component, skeletalMeshExport, null, null, null, false, null, null, null, null);

    private void LoadPreviewActorModel(int actorIndex, PreviewActorModelComponent component,
        ExportEntry skeletalMeshExport, IReadOnlyList<IEntry> materialOverrides, ExportEntry geometryMorph,
        ExportEntry appearanceMorph, bool useStoredMorphLods, string slotName, Matrix4x4? localTransform,
        ExportEntry sourceActorExport = null, ExportEntry componentExport = null)
    {
        if (actorIndex < 0 || skeletalMeshExport is null)
        {
            return;
        }

        SkeletalMesh skeletalMesh = skeletalMeshExport.GetBinaryData<SkeletalMesh>();
        IMEPackage lightingLevel = levelPackages.FirstOrDefault()
                                   ?? dialogueNodePreview?.StageContext?.MainPackage
                                   ?? skeletalMeshExport.FileRef;
        ModelPreview<LEVertex> modelPreview = new(RenderContext, skeletalMesh, materialOverrides,
            loadOnlyFirstLod: true);
        modelPreview.PrepareGraphicsResources(RenderContext);
        while (previewActorModels.Count <= actorIndex)
        {
            previewActorModels.Add(new ActorModelSet());
        }
        SkeletalMesh bodySkeleton = component is PreviewActorModelComponent.Body
            ? skeletalMesh
            : previewActorAnimationStates.GetValueOrDefault(previewActors[actorIndex])?.SkeletalMesh;
        var componentRenderer = new SkinnedMeshRenderer();
        componentRenderer.BuildFromSkeletalMesh(skeletalMeshExport.Game, skeletalMesh.LODModels[0],
            skeletalMesh.RefSkeleton, bodySkeleton?.RefSkeleton);
        if (geometryMorph is not null)
        {
            BioMorphPreviewPipeline.ApplyGeometry(componentRenderer, skeletalMesh, 0, geometryMorph,
                useStoredMorphLods);
        }
        if (appearanceMorph is not null)
        {
            // BioMaterialOverride is actor appearance data. Apply it to every compiled component
            // material; shaders that do not expose a named skin/hair/eye parameter simply ignore it.
            BioMorphPreviewPipeline.ApplyMaterialOverrides(modelPreview, appearanceMorph, RenderContext);
        }
        if (actorIndex < previewActors.Count)
        {
            AttachPreviewActorComponentToLightEnvironment(previewActors[actorIndex], modelPreview, skeletalMesh,
                sourceActorExport, componentExport);
        }
        previewActorModels[actorIndex].Set(component, modelPreview, componentRenderer, slotName, localTransform);
        if (component is PreviewActorModelComponent.Body && actorIndex < previewActors.Count && skeletalMesh.LODModels.Length > 0)
        {
            var animationState = new PreviewActorAnimationState
            {
                SkeletalMesh = skeletalMesh,
                Renderer = componentRenderer,
                Player = new PreviewActorAnimationState.LayeredAnimationPlayer(skeletalMesh),
            };
            previewActorAnimationStates[previewActors[actorIndex]] = animationState;
            ApplyAssignedGestureToActor(previewActors[actorIndex]);
        }
        RequestGameShaderPreparation();
        SceneViewer.MarkRenderDirty();
    }

    private void RemovePreviewActorModel(int actorIndex)
    {
        if (actorIndex < 0 || actorIndex >= previewActorModels.Count)
        {
            return;
        }
        if (actorIndex < previewActors.Count)
        {
            DetachPreviewActorLightEnvironment(previewActors[actorIndex]);
        }
        previewActorModels[actorIndex]?.Dispose();
        previewActorModels.RemoveAt(actorIndex);
        SceneViewer.MarkRenderDirty();
    }

    private void ClearPreviewActorModels()
    {
        DetachAllPreviewActorLightEnvironments();
        foreach (ActorModelSet actorModel in previewActorModels)
        {
            actorModel?.Dispose();
        }
        previewActorModels.Clear();
        previewActorAnimationStates.Clear();
        SceneViewer?.MarkRenderDirty();
    }

    private void PreviewActorListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        selectedPreviewActor = PreviewActorListBox.SelectedItem as PreviewActorConfiguration;
        if (!ReferenceEquals(DialoguePreviewActorListBox.SelectedItem, selectedPreviewActor))
        {
            DialoguePreviewActorListBox.SelectedItem = selectedPreviewActor;
        }
        SynchronizePreviewActorControls();
        UpdatePreviewActorTrackAssignmentControls();
        SelectPreviewActor(PreviewActorListBox.SelectedIndex);
        UpdatePlaybackButton();
    }

    private void PreviewActorListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        FocusPreviewActor(PreviewActorListBox.SelectedIndex);
    }

    private void SelectPreviewActor(int actorIndex)
    {
        if (actorIndex < 0 || actorIndex >= previewActors.Count)
        {
            previewActorWidgetActive = false;
            RenderContext.TransformWidget.Attach = CameraFramingMode ? null : SelectedKeyframe;
            SceneViewer.MarkRenderDirty();
            return;
        }
        previewActorWidgetTarget.SetTransform(previewActors[actorIndex].Origin);
        previewActorWidgetActive = true;
        RenderContext.TransformWidget.Attach = isPlayingMove || CameraFramingMode ? null : previewActorWidgetTarget;
        SceneViewer.MarkRenderDirty();
    }

    public override void FocusPreview()
    {
        if (PreviewActorListBox.SelectedIndex >= 0)
        {
            FocusPreviewActor(PreviewActorListBox.SelectedIndex);
        }
        else if (SelectedKeyframe is { } keyframe)
        {
            StopPlayback();
            SnapCameraToKey(keyframe);
        }
    }

    private void FocusPreviewActor(int actorIndex)
    {
        if (actorIndex < 0 || actorIndex >= previewActorModels.Count || actorIndex >= previewActors.Count
            || previewActorModels[actorIndex]?.Body is not { LODs.Count: > 0 } actorModel)
        {
            return;
        }

        CameraOrigin transform = previewActors[actorIndex].Origin;
        BoxSphereBounds bounds = actorModel.LODs[0].Mesh.BaseBounds.TransformBy(CreatePreviewActorTransform(transform));
        float distance = MathF.Max(bounds.SphereRadius, 50) * 2;
        (float sin, float cos) = MathF.SinCos(MathF.PI / 2.5f);
        StopPlayback(false);
        RenderContext.Camera.Position = new Vector3(bounds.Origin.X, bounds.Origin.Y + sin * distance,
            bounds.Origin.Z + cos * distance);
        RenderContext.Camera.OrientTowards(bounds.Origin);
        RenderContext.Camera.FocusDepth = 0;
        UpdateCameraPositionText();
        UpdateCameraRotationText();
        SceneViewer.MarkRenderDirty();
    }

    private void SynchronizePreviewActorControls()
    {
        if (selectedPreviewActor is null)
        {
            return;
        }

        updatingPreviewActorControls = true;
        SetPreviewActorOriginFields(selectedPreviewActor.Origin);
        PreviewActorTextBox.Text = selectedPreviewActor.ModelName;
        PreviewActorHeadTextBox.Text = string.IsNullOrEmpty(selectedPreviewActor.HeadModelName) ? PreviewActorModelDefaults.NoneMeshName : selectedPreviewActor.HeadModelName;
        PreviewActorHairTextBox.Text = string.IsNullOrEmpty(selectedPreviewActor.HairModelName) ? PreviewActorModelDefaults.NoneMeshName : selectedPreviewActor.HairModelName;
        PreviewActorGestureComboBox.Items.Refresh();
        PreviewActorGestureComboBox.SelectedItem = previewActorGestureAssignments.GetValueOrDefault(selectedPreviewActor)
                                                ?? GestureTrackOption.None;
        UpdatePreviewActorGestureStatus();
        UpdatePreviewActorRotationDialIndicator();
        updatingPreviewActorControls = false;
    }

    private void DialoguePreviewActorListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(PreviewActorListBox.SelectedItem, DialoguePreviewActorListBox.SelectedItem))
        {
            PreviewActorListBox.SelectedItem = DialoguePreviewActorListBox.SelectedItem;
        }
    }

    private void StartDialoguePreviewAudio(float time)
    {
        PreviewActorConfiguration speakingActor = previewActors.FirstOrDefault(IsDialogueNodeSpeaker);
        if (speakingActor is null)
        {
            return;
        }

        if (!LoadDialoguePreviewAudio())
        {
            return;
        }
        DialoguePreviewSoundpanel.StopPlaying();
        float audioTime = Math.Max(0, time - dialogueNodePreview.VoStartTime);
        dialoguePreviewAudioStarted = DialoguePreviewSoundpanel.StartOrPausePlaying(audioTime);
    }

    private void UpdateDialoguePreviewAudio(float time)
    {
        if (dialogueNodePreview is null || dialoguePreviewAudioStarted || time < dialogueNodePreview.VoStartTime)
        {
            return;
        }

        if (faceOnlyVoAudioStarted && activeFaceOnlyVoEvent is { } faceOnlyVo
            && faceOnlyVo.Node.LineStrRef == dialogueNodePreview.Node.LineStrRef)
        {
            return;
        }

        StartDialoguePreviewAudio(time);
    }

    private bool LoadDialoguePreviewAudio()
    {
        ExportEntry audio = activeDialogueSegmentRuntime?.DialogueAudio
                            ?? GetDialogueNodeAudio(dialogueNodePreview?.Node);
        if (audio is null)
        {
            DialoguePreviewSoundpanel.UnloadExport();
            return false;
        }
        DialoguePreviewSoundpanel.LoadExport(audio);
        return true;
    }

    private void PreviewActorTrackMove_Click(object sender, RoutedEventArgs e)
    {
        if (selectedPreviewActor is null || sender is not Button button)
        {
            return;
        }

        TrackMovePlaybackOption assignedTrack = previewActorTrackAssignments.GetValueOrDefault(selectedPreviewActor);
        var menu = new ContextMenu { PlacementTarget = button };
        var unassignedItem = new MenuItem
        {
            Header = "Unassigned",
            IsCheckable = true,
            IsChecked = assignedTrack is null,
            Tag = TrackMovePlaybackOption.None,
        };
        unassignedItem.Click += PreviewActorTrackMoveMenuItem_Click;
        menu.Items.Add(unassignedItem);
        menu.Items.Add(new Separator());
        ExportEntry[] cameraTrackMoves = dialoguePreviewCameraActors
            .Where(option => option?.TrackMove is not null)
            .Select(option => option.TrackMove)
            .ToArray();
        foreach (TrackMovePlaybackOption trackMove in availableTrackMoves.Where(option =>
                     dialogueNodePreview is null
                     || IsEligibleActorTrackMove(option.TrackMove, cameraTrackMoves)
                     && IsEligibleActorTrackGroup(option.Group, selectedPreviewActor.ActorTag)))
        {
            var item = new MenuItem
            {
                Header = trackMove.DisplayName.Replace("_", "__"),
                IsCheckable = true,
                IsChecked = IsSameExport(trackMove.TrackMove, assignedTrack?.TrackMove),
                Tag = trackMove,
            };
            item.Click += PreviewActorTrackMoveMenuItem_Click;
            menu.Items.Add(item);
        }

        menu.IsOpen = true;
    }

    private void PreviewActorTrackMoveMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (selectedPreviewActor is null || sender is not MenuItem { Tag: TrackMovePlaybackOption trackMove })
        {
            return;
        }

        if (trackMove.TrackMove is null)
        {
            previewActorTrackAssignments.Remove(selectedPreviewActor);
            activeDialogueSegmentRuntime?.ActorTrackAssignments.Remove(selectedPreviewActor.ActorTag);
        }
        else if (dialogueNodePreview is null
                 || IsEligibleActorTrackGroup(trackMove.Group, selectedPreviewActor.ActorTag))
        {
            previewActorTrackAssignments[selectedPreviewActor] = trackMove;
            if (activeDialogueSegmentRuntime is not null)
            {
                activeDialogueSegmentRuntime.ActorTrackAssignments[selectedPreviewActor.ActorTag] = trackMove;
            }
        }

        MarkActiveDialogueNodePreviewChanged();
        if (playbackActors.FirstOrDefault(state => ReferenceEquals(state.Actor, selectedPreviewActor)) is { } playbackState)
        {
            playbackState.TrackMove = trackMove.TrackMove is null ? null : trackMove;
            playbackState.MoveFrame = GetTrackMoveFrame(playbackState.TrackMove);
        }
        UpdatePreviewActorTrackAssignmentControls();
        RefreshKeyframeTrackMoveTabs();
        UpdatePlaybackButton();
    }

    private void UpdatePreviewActorTrackAssignmentControls()
    {
        TrackMovePlaybackOption trackMove = selectedPreviewActor is null
            ? null
            : previewActorTrackAssignments.GetValueOrDefault(selectedPreviewActor);
        PreviewActorTrackMoveTextBlock.Text = trackMove?.DisplayName ?? "Unassigned";
        PreviewActorTrackMoveButton.IsEnabled = selectedPreviewActor is not null && availableTrackMoves.Count > 0;
    }

    private void PreviewActorGesture_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // Activating a cached node clears and repopulates this ComboBox. That transient selection
        // change must not remove the selected actor's gesture from the node we are leaving.
        if (updatingPreviewActorControls || suppressDialogueCacheEditTracking || selectedPreviewActor is null)
        {
            return;
        }

        if (PreviewActorGestureComboBox.SelectedItem is GestureTrackOption { Track: not null } gesture)
        {
            previewActorGestureAssignments[selectedPreviewActor] = gesture;
            if (activeDialogueSegmentRuntime is not null)
            {
                activeDialogueSegmentRuntime.ActorGestureAssignments[selectedPreviewActor.ActorTag] = gesture;
            }
        }
        else
        {
            previewActorGestureAssignments.Remove(selectedPreviewActor);
            activeDialogueSegmentRuntime?.ActorGestureAssignments.Remove(selectedPreviewActor.ActorTag);
        }

        MarkActiveDialogueNodePreviewChanged();

        ApplyAssignedGestureToActor(selectedPreviewActor);
        UpdatePreviewActorGestureStatus();
        SceneViewer.MarkRenderDirty();
    }

    private void ApplyAssignedGestureToActor(PreviewActorConfiguration actor, float? playbackDuration = null,
        float? startingPoseTimeOverride = null)
    {
        if (!previewActorAnimationStates.TryGetValue(actor, out PreviewActorAnimationState animationState))
        {
            return;
        }

        if (!previewActorGestureAssignments.TryGetValue(actor, out GestureTrackOption gesture)
            || gesture.Timeline.Count == 0 && gesture.StartingPose is null)
        {
            animationState.Clear();
            UpdatePreviewActorSkinning(actor);
            return;
        }

        previewActorTrackAssignments.TryGetValue(actor, out TrackMovePlaybackOption movementTrack);
        int movementKeyCount = movementTrack?.Model?.Keyframes?.Count ?? 0;
        bool cachedAlignedPlayerLocomotion = activeDialogueSegmentRuntime?.AlignedPlayerRootMotionActors
            .Contains(actor.ActorTag) == true;
        animationState.SetTimeline(gesture.StartingPose, gesture.Timeline, previewActorGesturePackageCache,
            playbackDuration ?? activeDialogueSegmentRuntime?.Segment.Duration, gesture,
            maskDialogueOverlayStaticBones: isDialogueConversationPreview,
            // Multi-key TrackMoves own their visible spline locomotion. A one-key TrackMove is
            // different: dialogue Matinees pair that anchor with sliced locomotion gestures, so
            // their authored Root must be normalized and applied as an actor-space delta instead
            // of leaving each clip's absolute Root coordinates on the mesh.
            extractRootTranslation: ShouldExtractDialogueGestureRootTranslation(isDialogueConversationPreview,
                movementKeyCount, isCacheEvaluation: false,
                oneKeyTrackOwnsLocomotion: movementKeyCount == 1
                                            && (IsStageAttachedOneKeyPlayerLocomotion(actor, movementTrack)
                                                || cachedAlignedPlayerLocomotion)),
            startingPoseTimeOverride: startingPoseTimeOverride,
            animResolver: GetCachedDecompressedAnimSequence);
        UpdatePreviewActorSkinning(actor);
    }

    internal static bool ShouldExtractDialogueGestureRootTranslation(bool isConversationPreview,
        int movementKeyCount, bool isCacheEvaluation = true, bool oneKeyTrackOwnsLocomotion = false)
    {
        // A multi-key TrackMove supplies the visible spline path; hidden cache evaluation extracts
        // only the gesture motion that continues after its final key. A one-key TrackMove instead
        // supplies an actor anchor. Some shipped conversations (for example Cerberus Miranda E1)
        // build the entire walk from successive slices of one root-moving gesture. Extracting in
        // both visible and cache evaluation keeps those slices relative to their authored starts
        // and carries the resulting actor transform forward without absolute skeletal-Root drift.
        // With no TrackMove, keep motion on the skeletal Root so it cannot alter inherited actor
        // placement merely because a gesture contains incidental translation.
        return isConversationPreview
               && (movementKeyCount == 1 && oneKeyTrackOwnsLocomotion
                   || isCacheEvaluation && movementKeyCount > 1);
    }

    private bool IsStageAttachedOneKeyPlayerLocomotion(PreviewActorConfiguration actor,
        TrackMovePlaybackOption trackMove)
    {
        if (trackMove?.Model?.Keyframes is not { Count: 1 } keys)
        {
            return false;
        }

        CameraOrigin originalOrigin = activeDialogueSegmentRuntime?.StartActorOrigins
            .GetValueOrDefault(actor.ActorTag, actor.Origin) ?? actor.Origin;
        var state = new PreviewActorPlaybackState
        {
            Actor = actor,
            TrackMove = trackMove,
            OriginalOrigin = originalOrigin,
            MoveFrame = GetTrackMoveFrame(trackMove),
        };
        CameraOrigin trackOrigin = ResolveActorTrackOrigin(state, EvaluateTrackMove(trackMove, keys[0].Time));
        return IsStageAttachedOneKeyPlayerLocomotion(actor, trackMove, originalOrigin, trackOrigin);
    }

    private bool IsStageAttachedOneKeyPlayerLocomotion(PreviewActorConfiguration actor,
        TrackMovePlaybackOption trackMove, CameraOrigin inheritedOrigin, CameraOrigin trackOrigin) =>
        string.Equals(actor?.ActorTag, "Player", StringComparison.OrdinalIgnoreCase)
        && trackMove?.Model?.Keyframes is { Count: 1 }
        && dialogueNodePreview?.StageContext?.ActorOrigins.TryGetValue("Player",
            out CameraOrigin stageAttachment) == true
        && ShouldAlignStageAttachedPlayerRootMotion(trackOrigin, stageAttachment, inheritedOrigin);

    internal static bool ShouldAlignStageAttachedPlayerRootMotion(CameraOrigin trackOrigin,
        CameraOrigin stageAttachment, CameraOrigin inheritedOrigin)
    {
        // StartConversation initially binds Player to the stage slot. A displaced one-key TrackMove
        // may then pair with a root-moving gesture to walk that pawn into the bound slot. Only apply
        // this correction while the inherited pawn is still on that slot: later dialogue nodes can
        // use legitimate one-key anchors after a preceding TrackMove has moved the pawn elsewhere.
        if (!IsStageAttachedPlayerTrackDisplaced(trackOrigin, stageAttachment))
        {
            return false;
        }

        var inheritedStageOffset = new Vector2(inheritedOrigin.Location.X - stageAttachment.Location.X,
            inheritedOrigin.Location.Y - stageAttachment.Location.Y);
        return inheritedStageOffset.LengthSquared() <= 0.0001f;
    }

    internal static bool IsStageAttachedPlayerTrackDisplaced(CameraOrigin trackOrigin,
        CameraOrigin stageAttachment)
    {
        // Stage Player origins contain the pawn-height correction while TrackMoves contain the mesh
        // height, so only compare the authored floor-plane placement. Treat sub-centimetre deltas as
        // serialization noise rather than an instruction to extract gesture locomotion.
        var displacement = new Vector2(stageAttachment.Location.X - trackOrigin.Location.X,
            stageAttachment.Location.Y - trackOrigin.Location.Y);
        return displacement.LengthSquared() > 0.0001f;
    }

    internal static CameraOrigin ApplyDialogueGestureRootMotion(CameraOrigin origin, Vector3 localTranslation)
    {
        if (localTranslation == Vector3.Zero)
        {
            return origin;
        }

        Matrix4x4 actorRotation = Rotator.FromDegreesVector(origin.Rotation).ToRotationMatrix();
        Vector3 worldTranslation = Vector3.TransformNormal(localTranslation, actorRotation);
        return new CameraOrigin(origin.Location + worldTranslation, origin.Rotation);
    }

    private float ResolveStageAttachedRootMotionYawOffset(CameraOrigin trackOrigin, Vector3 localTranslation,
        bool stageAttachedOneKeyPlayerLocomotion)
    {
        if (localTranslation == Vector3.Zero
            || !stageAttachedOneKeyPlayerLocomotion
            || dialogueNodePreview?.StageContext?.ActorOrigins.TryGetValue("Player",
                out CameraOrigin stageAttachment) != true)
        {
            return 0f;
        }

        // SeqVar_Player has no concrete actor export, but StartConversation still binds the live
        // pawn to a stage node. A one-key Player TrackMove commonly places that pawn offstage and
        // lets a root-moving gesture carry it toward the bound node. The authored skeletal Root
        // axes need not match the TrackMove/stage axes, so align the complete endpoint displacement
        // to that node once. Playback reuses this stable yaw for every frame, preserving the shape
        // of the authored path without changing direction midway through the gesture.
        return CalculateStageAttachedRootMotionYawOffset(trackOrigin, stageAttachment, localTranslation);
    }

    private static float ResolveStageAttachedRootMotionFacingYawOffset(Vector3 localTranslation,
        bool stageAttachedOneKeyPlayerLocomotion)
    {
        // Male Shepard's stage-attached pawn and the authored locomotion Root use opposite facing
        // hemispheres. Apply this after translation is resolved so it changes only the rendered
        // pawn facing and cannot rotate the already stage-aligned displacement vector.
        return localTranslation != Vector3.Zero && stageAttachedOneKeyPlayerLocomotion
            ? 180f
            : 0f;
    }

    internal static float CalculateStageAttachedRootMotionYawOffset(CameraOrigin trackOrigin,
        CameraOrigin stageAttachment, Vector3 localTranslation)
    {
        var localMovement = new Vector2(localTranslation.X, localTranslation.Y);
        var targetMovement = new Vector2(stageAttachment.Location.X - trackOrigin.Location.X,
            stageAttachment.Location.Y - trackOrigin.Location.Y);
        if (localMovement.LengthSquared() <= 0.000001f || targetMovement.LengthSquared() <= 0.000001f)
        {
            return 0f;
        }

        Matrix4x4 actorRotation = Rotator.FromDegreesVector(trackOrigin.Rotation).ToRotationMatrix();
        Vector3 worldMovement = Vector3.TransformNormal(localTranslation, actorRotation);
        float worldMovementYaw = MathF.Atan2(worldMovement.Y, worldMovement.X) * 180f / MathF.PI;
        float targetYaw = MathF.Atan2(targetMovement.Y, targetMovement.X) * 180f / MathF.PI;
        float yawOffset = (targetYaw - worldMovementYaw + 180f) % 360f;
        if (yawOffset < 0f)
        {
            yawOffset += 360f;
        }
        return yawOffset - 180f;
    }

    internal static Vector3 RotateDialogueGestureRootMotion(Vector3 localTranslation, float yawOffset)
    {
        if (localTranslation == Vector3.Zero || MathF.Abs(yawOffset) <= 0.000001f)
        {
            return localTranslation;
        }

        return Vector3.TransformNormal(localTranslation,
            Matrix4x4.CreateRotationZ(yawOffset * MathF.PI / 180f));
    }

    internal static CameraOrigin ApplyDialogueGestureRootMotionFacing(CameraOrigin origin, float yawOffset)
    {
        if (MathF.Abs(yawOffset) <= 0.000001f)
        {
            return origin;
        }

        Vector3 rotation = origin.Rotation;
        rotation.Z = (float)NormalizeAngle(rotation.Z + yawOffset);
        return new CameraOrigin(origin.Location, rotation);
    }

    private void UpdatePreviewActorGestureStatus()
    {
        if (selectedPreviewActor is null)
        {
            SetPreviewActorStatus("Select or add an actor to assign a gesture.");
            return;
        }

        if (!previewActorGestureAssignments.TryGetValue(selectedPreviewActor, out GestureTrackOption gesture))
        {
            SetPreviewActorStatus(availableGestureTracks.Count > 1
                ? "No gesture assigned to this actor."
                : "No gesture tracks were found under this InterpData.");
            return;
        }

        SetPreviewActorStatus(gesture.Status);
    }

    private void UpdatePreviewActorSkinning(PreviewActorConfiguration actor)
    {
        int actorIndex = previewActors.IndexOf(actor);
        if (actorIndex < 0 || actorIndex >= previewActorModels.Count
            || !previewActorAnimationStates.TryGetValue(actor, out PreviewActorAnimationState animationState)
            || previewActorModels[actorIndex]?.Body is not { LODs.Count: > 0 } actorModel)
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

    private void PreviewActorTransform_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (updatingPreviewActorControls || selectedPreviewActor is null
            || !TryReadPreviewActorOrigin(out CameraOrigin origin))
        {
            return;
        }
        selectedPreviewActor.Origin = origin;
        RecordActiveDialogueActorOrigin(selectedPreviewActor, origin);
        previewActorWidgetTarget.SetTransform(origin);
        UpdatePreviewActorRotationDialIndicator();
        SavePreviewActorLayout();
        SceneViewer.MarkRenderDirty();
    }

    private bool TryReadPreviewActorOrigin(out CameraOrigin origin)
    {
        origin = default;
        if (!float.TryParse(PreviewActorXTextBox.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out float x)
            || !float.TryParse(PreviewActorYTextBox.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out float y)
            || !float.TryParse(PreviewActorZTextBox.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out float z)
            || !float.TryParse(PreviewActorRollTextBox.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out float roll)
            || !float.TryParse(PreviewActorPitchTextBox.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out float pitch)
            || !float.TryParse(PreviewActorYawTextBox.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out float yaw))
        {
            return false;
        }
        origin = new CameraOrigin(new Vector3(x, y, z), new Vector3(roll, pitch, yaw));
        return true;
    }

    private void SetPreviewActorOriginFields(CameraOrigin origin)
    {
        PreviewActorXTextBox.Text = origin.Location.X.ToString("0.###", CultureInfo.CurrentCulture);
        PreviewActorYTextBox.Text = origin.Location.Y.ToString("0.###", CultureInfo.CurrentCulture);
        PreviewActorZTextBox.Text = origin.Location.Z.ToString("0.###", CultureInfo.CurrentCulture);
        PreviewActorRollTextBox.Text = origin.Rotation.X.ToString("0.###", CultureInfo.CurrentCulture);
        PreviewActorPitchTextBox.Text = origin.Rotation.Y.ToString("0.###", CultureInfo.CurrentCulture);
        PreviewActorYawTextBox.Text = origin.Rotation.Z.ToString("0.###", CultureInfo.CurrentCulture);
    }

    private void SetSelectedPreviewActorOrigin(CameraOrigin origin)
    {
        if (selectedPreviewActor is null)
        {
            return;
        }
        selectedPreviewActor.Origin = origin;
        RecordActiveDialogueActorOrigin(selectedPreviewActor, origin);
        previewActorWidgetTarget.SetTransform(origin);
        SynchronizePreviewActorControls();
        SavePreviewActorLayout();
        SceneViewer.MarkRenderDirty();
    }

    private void PreviewActorLocationScrubAxis_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string axes })
        {
            previewActorLocationScrubAxes = axes;
        }
    }

    private void PreviewActorLocationScrub_DragStarted(object sender, DragStartedEventArgs e)
    {
        if (selectedPreviewActor is null)
        {
            e.Handled = true;
            return;
        }
        previewActorLocationScrubAccumulator = 0;
        previewActorLocationScrubPreviousHorizontalChange = 0;
    }

    private void PreviewActorLocationScrub_DragDelta(object sender, DragDeltaEventArgs e)
    {
        if (selectedPreviewActor is null || !double.IsFinite(e.HorizontalChange))
        {
            return;
        }

        double horizontalChange = e.HorizontalChange - previewActorLocationScrubPreviousHorizontalChange;
        previewActorLocationScrubPreviousHorizontalChange = e.HorizontalChange;
        previewActorLocationScrubAccumulator += horizontalChange;
        double dragStep = SystemParameters.MinimumHorizontalDragDistance;
        int stepCount = (int)(previewActorLocationScrubAccumulator / dragStep);
        if (stepCount == 0)
        {
            return;
        }

        previewActorLocationScrubAccumulator -= stepCount * dragStep;
        Vector3 location = selectedPreviewActor.Origin.Location;
        if (previewActorLocationScrubAxes is "X" or "All") location.X += stepCount;
        if (previewActorLocationScrubAxes is "Y" or "All") location.Y += stepCount;
        if (previewActorLocationScrubAxes is "Z" or "All") location.Z += stepCount;
        SetSelectedPreviewActorOrigin(new CameraOrigin(location, selectedPreviewActor.Origin.Rotation));
    }

    private void PreviewActorLocationScrub_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        SavePreviewActorLayout();
    }

    private void PreviewActorRotationDialAxis_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string axes })
        {
            previewActorRotationDialAxes = axes;
            UpdatePreviewActorRotationDialIndicator();
        }
    }

    private void PreviewActorRotationDial_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (selectedPreviewActor is null)
        {
            return;
        }
        previewActorRotationDialPreviousAngle = GetPreviewActorRotationDialPointerAngle(e.GetPosition(PreviewActorRotationDial));
        previewActorRotationDialAngleAccumulator = 0;
        previewActorRotationDialDragging = PreviewActorRotationDial.CaptureMouse();
        e.Handled = true;
    }

    private void PreviewActorRotationDial_MouseMove(object sender, MouseEventArgs e)
    {
        if (!previewActorRotationDialDragging || selectedPreviewActor is null || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        double pointerAngle = GetPreviewActorRotationDialPointerAngle(e.GetPosition(PreviewActorRotationDial));
        double angleDelta = NormalizeAngle(pointerAngle - previewActorRotationDialPreviousAngle);
        previewActorRotationDialPreviousAngle = pointerAngle;
        previewActorRotationDialAngleAccumulator += angleDelta;
        const float increment = 5f;
        int stepCount = (int)(previewActorRotationDialAngleAccumulator / increment);
        if (stepCount == 0)
        {
            return;
        }

        previewActorRotationDialAngleAccumulator -= stepCount * increment;
        float delta = stepCount * increment;
        Vector3 rotation = selectedPreviewActor.Origin.Rotation;
        if (previewActorRotationDialAxes is "Roll" or "All") rotation.X += delta;
        if (previewActorRotationDialAxes is "Pitch" or "All") rotation.Y += delta;
        if (previewActorRotationDialAxes is "Yaw" or "All") rotation.Z += delta;
        SetSelectedPreviewActorOrigin(new CameraOrigin(selectedPreviewActor.Origin.Location, rotation));
        e.Handled = true;
    }

    private void PreviewActorRotationDial_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!previewActorRotationDialDragging)
        {
            return;
        }
        previewActorRotationDialDragging = false;
        PreviewActorRotationDial.ReleaseMouseCapture();
        SavePreviewActorLayout();
        e.Handled = true;
    }

    private void PreviewActorRotationDial_LostMouseCapture(object sender, MouseEventArgs e)
    {
        previewActorRotationDialDragging = false;
    }

    private void UpdatePreviewActorRotationDialIndicator()
    {
        if (PreviewActorRotationDialIndicator?.RenderTransform is not System.Windows.Media.RotateTransform transform)
        {
            return;
        }
        Vector3 rotation = selectedPreviewActor?.Origin.Rotation ?? Vector3.Zero;
        transform.Angle = previewActorRotationDialAxes switch
        {
            "Roll" => rotation.X,
            "Pitch" => rotation.Y,
            "Yaw" => rotation.Z,
            _ => (rotation.X + rotation.Y + rotation.Z) / 3f
        };
    }

    private static double GetPreviewActorRotationDialPointerAngle(Point point)
        => Math.Atan2(point.Y - 45d, point.X - 45d) * 180d / Math.PI + 90d;

    private void PreviewActorMoveGizmo_Checked(object sender, RoutedEventArgs e)
    {
        RenderContext.TransformWidget.Mode = EWidgetMode.Translate;
        RenderContext.TransformWidget.VisibleAxes = EWidgetAxis.XYZ;
        SceneViewer?.MarkRenderDirty();
    }

    private void PreviewActorRotateGizmo_Checked(object sender, RoutedEventArgs e)
    {
        RenderContext.TransformWidget.Mode = EWidgetMode.Rotate;
        RenderContext.TransformWidget.VisibleAxes = EWidgetAxis.XYZ;
        SceneViewer?.MarkRenderDirty();
    }

    private void PreviewActorGizmo_TransformChanged(CameraOrigin origin)
    {
        if (selectedPreviewActor is null)
        {
            return;
        }
        selectedPreviewActor.Origin = origin;
        RecordActiveDialogueActorOrigin(selectedPreviewActor, origin);
        updatingPreviewActorControls = true;
        SetPreviewActorOriginFields(origin);
        UpdatePreviewActorRotationDialIndicator();
        updatingPreviewActorControls = false;
        SavePreviewActorLayout();
        SceneViewer.MarkRenderDirty();
    }

    private void RecordActiveDialogueActorOrigin(PreviewActorConfiguration actor, CameraOrigin origin)
    {
        if (!isDialogueConversationPreview || suppressDialogueCacheEditTracking
            || activeDialogueSegmentRuntime is null || actor is null)
        {
            return;
        }
        activeDialogueSegmentRuntime.ActorOriginOverrides[actor.ActorTag] = origin;
        if (playbackActors.FirstOrDefault(state => ReferenceEquals(state.Actor, actor)) is { } playbackState)
        {
            playbackState.OriginalOrigin = origin;
        }
        MarkActiveDialogueNodePreviewChanged();
    }

    private void MarkActiveDialogueNodePreviewChanged()
    {
        if (!isDialogueConversationPreview || suppressDialogueCacheEditTracking
            || activeDialogueSegmentRuntime is null)
        {
            return;
        }
        if (isPlayingDialogueTimeline)
        {
            PauseDialogueTimeline();
        }
        activeDialogueSegmentRuntime.HasPendingPreviewChanges = true;
        UpdateDialogueNodeCommitButton();
        ScheduleDialogueWorkingMemoryCapture();
    }

    private void UseSelectedKeyframeForPreviewActor_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedKeyframe is { } keyframe)
        {
            SetSelectedPreviewActorOrigin(new CameraOrigin(keyframe.Location, keyframe.Rotation));
        }
    }

    private void UseViewportLocationForPreviewActor_Click(object sender, RoutedEventArgs e)
    {
        if (selectedPreviewActor is not null)
        {
            SetSelectedPreviewActorOrigin(new CameraOrigin(RenderContext.Camera.Position, selectedPreviewActor.Origin.Rotation));
        }
    }

    private void UseViewportTransformForPreviewActor_Click(object sender, RoutedEventArgs e)
    {
        const float radiansToDegrees = 180f / MathF.PI;
        SetSelectedPreviewActorOrigin(new CameraOrigin(RenderContext.Camera.Position,
            new Vector3(RenderContext.Camera.Roll, RenderContext.Camera.Pitch, RenderContext.Camera.Yaw) * radiansToDegrees));
    }

    private void ResetPreviewActor_Click(object sender, RoutedEventArgs e)
    {
        if (selectedPreviewActor is null)
        {
            return;
        }
        ResetSelectedPreviewActorModels();
        CameraOrigin origin = SelectedKeyframe is null
            ? new CameraOrigin(RenderContext.Camera.Position, Vector3.Zero)
            : new CameraOrigin(SelectedKeyframe.Location, SelectedKeyframe.Rotation);
        SetSelectedPreviewActorOrigin(origin);
        LoadSelectedPreviewActorModel();
    }

    private void ResetPreviewActorModels_Click(object sender, RoutedEventArgs e)
    {
        ResetSelectedPreviewActorModels();
        LoadSelectedPreviewActorModel();
        SynchronizePreviewActorControls();
        SavePreviewActorLayout();
    }

    private void ResetSelectedPreviewActorModels()
    {
        if (selectedPreviewActor is null || previewAssetDatabase is null
            || previewActorMeshes.Count == 0)
        {
            return;
        }
        foreach (PreviewActorModelComponent component in Enum.GetValues<PreviewActorModelComponent>())
        {
            MeshRecord mesh = PreviewActorModelDefaults.FindDefaultMesh(previewActorMeshes, previewAssetDatabase, component, previewActorGame);
            if (mesh is not null)
            {
                SetPreviewActorModelName(selectedPreviewActor, component, mesh.MeshName);
                TryLoadPreviewActorModel(previewActors.IndexOf(selectedPreviewActor), component, mesh, true, out _);
            }
        }
    }
}
