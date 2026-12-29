using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using LegendaryExplorer.Tools.LevelEditor.Scene3D;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.ObjectInfo;

namespace LegendaryExplorer.Tools.InterpEditor;

/// <summary>
/// Pre-parsed cinematic track helpers for the Dialogue 3D Preview, incorporating game-accurate
/// parsing and evaluation rules (BioEvtSysTrackLighting, InterpTrackVisibility,
/// InterpTrackAnimControl / Camera_World booms, BioEvtSysTrackSwitchCamera view cuts,
/// race-aware gesture resolution, and automatic level/squadmate discovery).
/// </summary>
internal static class DialoguePreviewTracks
{
    /// <summary>
    /// Float32 key-time epsilon matching UE3's cooked keyframe timestamps (e.g. 4.9 stored as 4.900000095).
    /// </summary>
    public const float TimeEpsilon = 1e-4f;

    public const float DefaultRigFitMin = 0.5f;

    // -------------------------------------------------------------------------
    // BioEvtSysTrackLighting (SFXLightRig + Rim + Key/Fill scaling per shot)
    // -------------------------------------------------------------------------

    internal sealed record LightingKey(
        float Time,
        ExportEntry LightRigExport,
        BioLightRig LightRig,
        string LightRigName,
        float OrientationDegrees,
        Vector3 KeyScale,
        Vector3 FillScale,
        Vector4 RimColor,
        float RimScale,
        float RimYaw,
        float RimPitch,
        string RimControl,
        string LightingType,
        string TargetBoneName,
        bool CastShadows,
        float BouncedLightingIntensity,
        bool LockEnvironment,
        bool UseForNextCamera)
    {
        public bool IsCinematic =>
            string.Equals(LightingType, "ConvLighting_Cinematic", StringComparison.OrdinalIgnoreCase);
    }

    internal sealed class LightingTrack
    {
        public string ActorTag { get; init; }
        public ExportEntry Group { get; init; }
        public ExportEntry Track { get; init; }
        public IReadOnlyList<LightingKey> Keys { get; init; } = [];

        /// <summary>
        /// Evaluates the active lighting key at <paramref name="time"/>, respecting
        /// <see cref="LightingKey.UseForNextCamera"/> deferred keys when director cut times are supplied.
        /// </summary>
        public LightingKey GetActiveKeyAt(float time, IReadOnlyList<float> cameraCutTimes = null)
        {
            LightingKey active = null;
            for (int i = 0; i < Keys.Count; i++)
            {
                LightingKey key = Keys[i];
                float effectiveTime = key.Time;
                if (key.UseForNextCamera && cameraCutTimes is { Count: > 0 })
                {
                    bool foundNextCut = false;
                    for (int c = 0; c < cameraCutTimes.Count; c++)
                    {
                        if (cameraCutTimes[c] >= key.Time - TimeEpsilon)
                        {
                            effectiveTime = cameraCutTimes[c];
                            foundNextCut = true;
                            break;
                        }
                    }
                    if (!foundNextCut)
                    {
                        continue;
                    }
                }

                if (effectiveTime <= time + TimeEpsilon)
                {
                    active = key;
                }
            }
            return active;
        }
    }

    public static IReadOnlyList<LightingKey> ParseLightingKeys(ExportEntry track, PackageCache packageCache)
    {
        if (track is null || !track.IsA("BioEvtSysTrackLighting"))
        {
            return [];
        }

        PropertyCollection props = track.GetProperties();
        if (props.GetProp<BoolProperty>("bDisableTrack")?.Value == true)
        {
            return [];
        }

        var lightingKeys = props.GetProp<ArrayProperty<StructProperty>>("m_aLightingKeys");
        var trackKeys = props.GetProp<ArrayProperty<StructProperty>>("m_aTrackKeys");
        int count = Math.Min(lightingKeys?.Count ?? 0, trackKeys?.Count ?? 0);
        if (count == 0)
        {
            return [];
        }

        var result = new List<LightingKey>(count);
        for (int i = 0; i < count; i++)
        {
            PropertyCollection d = lightingKeys[i].Properties;
            PropertyCollection tk = trackKeys[i].Properties;

            float time = tk.GetProp<FloatProperty>("fTime")?.Value ?? 0f;
            ExportEntry rigExport = ResolveExport(d.GetProp<ObjectProperty>("LightRig")?.ResolveToEntry(track.FileRef),
                packageCache);
            BioLightRig rig = null;
            if (rigExport is not null)
            {
                try
                {
                    rig = BioLightRig.Read(rigExport, packageCache);
                }
                catch
                {
                    rig = null;
                }
            }

            Vector3 keyScale = new(
                d.GetProp<FloatProperty>("KeyLight_Scale_Red")?.Value ?? 1f,
                d.GetProp<FloatProperty>("KeyLight_Scale_Green")?.Value ?? 1f,
                d.GetProp<FloatProperty>("KeyLight_Scale_Blue")?.Value ?? 1f);
            Vector3 fillScale = new(
                d.GetProp<FloatProperty>("FillLight_Scale_Red")?.Value ?? 1f,
                d.GetProp<FloatProperty>("FillLight_Scale_Green")?.Value ?? 1f,
                d.GetProp<FloatProperty>("FillLight_Scale_Blue")?.Value ?? 1f);

            // LightEnvironmentSettings stores RimLightColor as FColor / 255 (alpha included).
            Vector4 rimColor = Vector4.Zero;
            if (d.GetProp<StructProperty>("RimLightColor") is { } rimColorProp)
            {
                byte r = rimColorProp.GetProp<ByteProperty>("R")?.Value ?? 0;
                byte g = rimColorProp.GetProp<ByteProperty>("G")?.Value ?? 0;
                byte b = rimColorProp.GetProp<ByteProperty>("B")?.Value ?? 0;
                byte a = rimColorProp.GetProp<ByteProperty>("A")?.Value ?? 0;
                rimColor = new Vector4(r / 255f, g / 255f, b / 255f, a / 255f);
            }

            string lightingType = d.GetProp<EnumProperty>("LightingType")?.Value.Instanced ?? "ConvLighting_Cinematic";
            string rimControl = d.GetProp<EnumProperty>("RimLightControl")?.Value.Instanced ?? "RLCT_Key";
            string targetBone = d.GetProp<NameProperty>("TargetBoneName")?.Value.Instanced ?? string.Empty;
            if (targetBone.Equals("None", StringComparison.OrdinalIgnoreCase))
            {
                targetBone = string.Empty;
            }

            result.Add(new LightingKey(
                Time: time,
                LightRigExport: rigExport,
                LightRig: rig,
                LightRigName: rigExport?.ObjectName.Instanced ?? string.Empty,
                OrientationDegrees: d.GetProp<FloatProperty>("LightRigOrientation")?.Value ?? 0f,
                KeyScale: keyScale,
                FillScale: fillScale,
                RimColor: rimColor,
                RimScale: d.GetProp<FloatProperty>("RimLightScale")?.Value ?? 0f,
                RimYaw: d.GetProp<FloatProperty>("RimLightYaw")?.Value ?? -33f,
                RimPitch: d.GetProp<FloatProperty>("RimLightPitch")?.Value ?? 30f,
                RimControl: rimControl,
                LightingType: lightingType,
                TargetBoneName: targetBone,
                CastShadows: d.GetProp<BoolProperty>("bCastShadows")?.Value ?? true,
                BouncedLightingIntensity: d.GetProp<FloatProperty>("BouncedLightingIntensity")?.Value ?? 0.3f,
                LockEnvironment: d.GetProp<BoolProperty>("bLockEnvironment")?.Value ?? false,
                UseForNextCamera: d.GetProp<BoolProperty>("bUseForNextCamera")?.Value ?? false));
        }

        result.Sort((a, b) => a.Time.CompareTo(b.Time));
        return result;
    }

    /// <summary>
    /// Applies a <see cref="LightingKey"/> onto a character's <see cref="DynamicLightEnvironment"/>,
    /// restoring baseline settings when <paramref name="key"/> is null or non-cinematic.
    /// </summary>
    public static void ApplyLightingKeyToEnvironment(DynamicLightEnvironment environment,
        LightEnvironmentBaseline baseline, LightingKey key)
    {
        if (environment is null || baseline is null)
        {
            return;
        }

        LightEnvironmentSettings s = environment.Settings;
        if (key is null || !key.IsCinematic)
        {
            baseline.RestoreTo(s);
            environment.InvalidateCachedLighting();
            return;
        }

        s.IsCinematicQuality = true;
        s.CinematicLightRig = key.LightRig;
        s.LightRigOrientation = key.OrientationDegrees;
        s.KeyLightScale = key.KeyScale;
        s.FillLightScale = key.FillScale;
        s.RimLightColor = key.RimColor;
        s.RimLightScale = key.RimScale;
        s.RimLightYaw = key.RimYaw;
        s.RimLightPitch = key.RimPitch;
        s.CastShadows = key.CastShadows;
        s.BouncedLightingFactor = key.BouncedLightingIntensity;
        environment.InvalidateCachedLighting();
    }

    internal sealed class LightEnvironmentBaseline
    {
        public bool IsCinematicQuality { get; init; }
        public BioLightRig CinematicLightRig { get; init; }
        public float LightRigOrientation { get; init; }
        public Vector3 KeyLightScale { get; init; }
        public Vector3 FillLightScale { get; init; }
        public Vector4 RimLightColor { get; init; }
        public float RimLightScale { get; init; }
        public float RimLightYaw { get; init; }
        public float RimLightPitch { get; init; }
        public bool CastShadows { get; init; }
        public float BouncedLightingFactor { get; init; }

        public static LightEnvironmentBaseline Capture(LightEnvironmentSettings s) => new()
        {
            IsCinematicQuality = s.IsCinematicQuality,
            CinematicLightRig = s.CinematicLightRig,
            LightRigOrientation = s.LightRigOrientation,
            KeyLightScale = s.KeyLightScale,
            FillLightScale = s.FillLightScale,
            RimLightColor = s.RimLightColor,
            RimLightScale = s.RimLightScale,
            RimLightYaw = s.RimLightYaw,
            RimLightPitch = s.RimLightPitch,
            CastShadows = s.CastShadows,
            BouncedLightingFactor = s.BouncedLightingFactor,
        };

        public void RestoreTo(LightEnvironmentSettings s)
        {
            s.IsCinematicQuality = IsCinematicQuality;
            s.CinematicLightRig = CinematicLightRig;
            s.LightRigOrientation = LightRigOrientation;
            s.KeyLightScale = KeyLightScale;
            s.FillLightScale = FillLightScale;
            s.RimLightColor = RimLightColor;
            s.RimLightScale = RimLightScale;
            s.RimLightYaw = RimLightYaw;
            s.RimLightPitch = RimLightPitch;
            s.CastShadows = CastShadows;
            s.BouncedLightingFactor = BouncedLightingFactor;
        }
    }

    // -------------------------------------------------------------------------
    // InterpTrackVisibility (EVTA_Show / EVTA_Hide / EVTA_Toggle)
    // -------------------------------------------------------------------------

    internal enum VisibilityAction
    {
        Hide,
        Show,
        Toggle
    }

    internal readonly record struct VisibilityKey(float Time, VisibilityAction Action);

    internal sealed class VisibilityTrack
    {
        public string ActorTag { get; init; }
        public bool InitialVisible { get; init; } = true;
        public IReadOnlyList<VisibilityKey> Keys { get; init; } = [];

        public bool IsVisibleAt(float time)
        {
            bool visible = InitialVisible;
            for (int i = 0; i < Keys.Count; i++)
            {
                if (Keys[i].Time > time + TimeEpsilon)
                {
                    break;
                }
                visible = Keys[i].Action switch
                {
                    VisibilityAction.Show => true,
                    VisibilityAction.Hide => false,
                    VisibilityAction.Toggle => !visible,
                    _ => visible,
                };
            }
            return visible;
        }
    }

    public static VisibilityTrack ParseVisibilityTrack(ExportEntry track, string actorTag, bool hiddenInLevel = false)
    {
        if (track is null || !track.IsA("InterpTrackVisibility"))
        {
            return null;
        }

        PropertyCollection props = track.GetProperties();
        if (props.GetProp<BoolProperty>("bDisableTrack")?.Value == true)
        {
            return null;
        }

        var rawKeys = props.GetProp<ArrayProperty<StructProperty>>("VisibilityTrack");
        if (rawKeys is not { Count: > 0 })
        {
            return null;
        }

        var keys = new List<VisibilityKey>(rawKeys.Count);
        foreach (StructProperty entry in rawKeys)
        {
            float time = entry.GetProp<FloatProperty>("Time")?.Value ?? 0f;
            string actionName = entry.GetProp<EnumProperty>("Action")?.Value.Instanced ?? "EVTA_Hide";
            VisibilityAction action = actionName.EndsWith("Show", StringComparison.OrdinalIgnoreCase)
                ? VisibilityAction.Show
                : actionName.EndsWith("Toggle", StringComparison.OrdinalIgnoreCase)
                    ? VisibilityAction.Toggle
                    : VisibilityAction.Hide;
            keys.Add(new VisibilityKey(time, action));
        }
        keys.Sort((a, b) => a.Time.CompareTo(b.Time));

        // UE3/ME3 rule (from ME3_Blender matinee.py): an actor about to be hidden starts visible,
        // one about to be shown starts hidden, and a leading toggle falls back to its level bHidden flag.
        bool initialVisible = keys[0].Action switch
        {
            VisibilityAction.Hide => true,
            VisibilityAction.Show => false,
            _ => !hiddenInLevel,
        };

        return new VisibilityTrack
        {
            ActorTag = actorTag,
            InitialVisible = initialVisible,
            Keys = keys,
        };
    }

    // -------------------------------------------------------------------------
    // Pre-parsed BioEvtSysTrackSwitchCamera (avoids per-frame property parsing)
    // -------------------------------------------------------------------------

    internal readonly record struct SwitchCameraKey(float Time, string StageCameraTag, bool UseForNextCamera);

    internal sealed class SwitchCameraTrackData
    {
        public ExportEntry Track { get; init; }
        public ExportEntry Group { get; init; }
        public IReadOnlyList<SwitchCameraKey> Keys { get; init; } = [];

        public SwitchCameraKey? GetActiveKey(float time, bool queued)
        {
            SwitchCameraKey? active = null;
            for (int i = 0; i < Keys.Count; i++)
            {
                SwitchCameraKey key = Keys[i];
                if (key.Time > time + TimeEpsilon)
                {
                    break;
                }
                if (key.UseForNextCamera == queued)
                {
                    active = key;
                }
            }
            return active;
        }
    }

    public static SwitchCameraTrackData ParseSwitchCameraTrack(ExportEntry track, ExportEntry group = null)
    {
        if (track is null || !track.IsA("BioEvtSysTrackSwitchCamera"))
        {
            return null;
        }

        PropertyCollection props = track.GetProperties();
        if (props.GetProp<BoolProperty>("bDisableTrack")?.Value == true)
        {
            return null;
        }

        var cameras = props.GetProp<ArrayProperty<StructProperty>>("m_aCameras");
        var trackKeys = props.GetProp<ArrayProperty<StructProperty>>("m_aTrackKeys");
        int count = Math.Min(cameras?.Count ?? 0, trackKeys?.Count ?? 0);
        if (count == 0)
        {
            return null;
        }

        var keys = new List<SwitchCameraKey>(count);
        for (int i = 0; i < count; i++)
        {
            float time = trackKeys[i].GetProp<FloatProperty>("fTime")?.Value ?? 0f;
            string tag = cameras[i].GetProp<NameProperty>("nmStageSpecificCam")?.Value.Instanced;
            bool queued = cameras[i].GetProp<BoolProperty>("bUseForNextCamera")?.Value == true;
            if (!string.IsNullOrWhiteSpace(tag) && !tag.Equals("None", StringComparison.OrdinalIgnoreCase))
            {
                keys.Add(new SwitchCameraKey(time, tag, queued));
            }
        }
        keys.Sort((a, b) => a.Time.CompareTo(b.Time));
        return keys.Count > 0
            ? new SwitchCameraTrackData { Track = track, Group = group, Keys = keys }
            : null;
    }

    /// <summary>
    /// Returns true if a director cut targeting <paramref name="groupName"/> should show the
    /// stage SwitchCamera (either the "Conversation" group or any group owning a SwitchCamera track).
    /// </summary>
    public static bool IsConversationCameraGroup(string groupName, IReadOnlySet<string> switchCameraGroupNames)
    {
        if (string.IsNullOrWhiteSpace(groupName))
        {
            return false;
        }
        return groupName.Equals("Conversation", StringComparison.OrdinalIgnoreCase)
               || (switchCameraGroupNames is not null && switchCameraGroupNames.Contains(groupName));
    }

    /// <summary>
    /// Returns true when the stage SwitchCamera should be active at <paramref name="time"/>
    /// even without an explicit earlier director cut (matching ME3_Blender's view_cuts).
    /// </summary>
    public static bool IsStageCameraLiveBeforeFirstCut(IReadOnlyList<float> directorCutTimes, float time)
    {
        if (directorCutTimes is not { Count: > 0 })
        {
            return true;
        }
        return directorCutTimes[0] > TimeEpsilon && time < directorCutTimes[0] - TimeEpsilon;
    }

    // -------------------------------------------------------------------------
    // InterpTrackAnimControl (Full-body animations & Camera_World boom cameras)
    // -------------------------------------------------------------------------

    internal readonly record struct AnimControlKey(
        float StartTime,
        string SequenceName,
        float StartOffset,
        float EndOffset,
        float PlayRate,
        bool Looping,
        bool Reverse);

    internal sealed class AnimControlTrackData
    {
        public ExportEntry Group { get; init; }
        public ExportEntry Track { get; init; }
        public IReadOnlyList<AnimControlKey> Keys { get; init; } = [];
        public IReadOnlyDictionary<string, ExportEntry> SequencesByName { get; init; } =
            new Dictionary<string, ExportEntry>(StringComparer.OrdinalIgnoreCase);

        public (AnimControlKey Key, float SequenceTime)? EvaluateAt(float time, Func<string, float?> sequenceLengthOf)
        {
            if (Keys.Count == 0)
            {
                return null;
            }

            int idx = 0;
            for (int i = 0; i < Keys.Count; i++)
            {
                if (Keys[i].StartTime <= time + TimeEpsilon)
                {
                    idx = i;
                }
                else
                {
                    break;
                }
            }

            AnimControlKey key = Keys[idx];
            float rate = key.PlayRate > 1e-5f ? key.PlayRate : 1f;
            float? length = sequenceLengthOf?.Invoke(key.SequenceName);
            if (length is null or <= 0f)
            {
                float fallback = MathF.Max(0f, time - key.StartTime) * rate + key.StartOffset;
                return (key, fallback);
            }

            float seqStart = Math.Clamp(key.StartOffset, 0f, length.Value);
            float seqEnd = Math.Clamp(length.Value - MathF.Max(0f, key.EndOffset), seqStart, length.Value);
            float span = MathF.Max(seqEnd - seqStart, 0.01f);
            float pos;
            if (time <= key.StartTime)
            {
                pos = 0f;
            }
            else
            {
                pos = (time - key.StartTime) * rate;
                pos = key.Looping ? pos % span : MathF.Min(pos, span);
            }
            float seqTime = key.Reverse ? seqEnd - pos : seqStart + pos;
            return (key, Math.Clamp(seqTime, 0f, length.Value));
        }
    }

    public static AnimControlTrackData ParseAnimControlTrack(ExportEntry group, ExportEntry track, PackageCache packageCache)
    {
        if (track is null || !track.IsA("InterpTrackAnimControl"))
        {
            return null;
        }

        PropertyCollection props = track.GetProperties();
        if (props.GetProp<BoolProperty>("bDisableTrack")?.Value == true)
        {
            return null;
        }

        var animSeqs = props.GetProp<ArrayProperty<StructProperty>>("AnimSeqs");
        if (animSeqs is not { Count: > 0 })
        {
            return null;
        }

        var keys = new List<AnimControlKey>(animSeqs.Count);
        foreach (StructProperty entry in animSeqs)
        {
            string seqName = entry.GetProp<NameProperty>("AnimSeqName")?.Value.Instanced;
            if (string.IsNullOrWhiteSpace(seqName) || seqName.Equals("None", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            keys.Add(new AnimControlKey(
                StartTime: entry.GetProp<FloatProperty>("StartTime")?.Value ?? 0f,
                SequenceName: seqName,
                StartOffset: entry.GetProp<FloatProperty>("AnimStartOffset")?.Value ?? 0f,
                EndOffset: entry.GetProp<FloatProperty>("AnimEndOffset")?.Value ?? 0f,
                PlayRate: entry.GetProp<FloatProperty>("AnimPlayRate")?.Value ?? 1f,
                Looping: entry.GetProp<BoolProperty>("bLooping")?.Value ?? false,
                Reverse: entry.GetProp<BoolProperty>("bReverse")?.Value ?? false));
        }
        if (keys.Count == 0)
        {
            return null;
        }
        keys.Sort((a, b) => a.StartTime.CompareTo(b.TimeComparisonKey()));

        var sequences = new Dictionary<string, ExportEntry>(StringComparer.OrdinalIgnoreCase);
        if (group?.GetProperty<ArrayProperty<ObjectProperty>>("GroupAnimSets") is { } groupAnimSets)
        {
            foreach (ObjectProperty setRef in groupAnimSets)
            {
                ExportEntry animSet = ResolveExport(setRef.ResolveToEntry(group.FileRef), packageCache);
                if (animSet?.GetProperty<ArrayProperty<ObjectProperty>>("Sequences") is not { } seqRefs)
                {
                    continue;
                }
                foreach (ObjectProperty seqRef in seqRefs)
                {
                    ExportEntry seqExport = ResolveExport(seqRef.ResolveToEntry(animSet.FileRef), packageCache);
                    if (seqExport?.ClassName != "AnimSequence")
                    {
                        continue;
                    }
                    string name = seqExport.GetProperty<NameProperty>("SequenceName")?.Value.Instanced
                                  ?? seqExport.ObjectName.Instanced;
                    sequences.TryAdd(name, seqExport);
                }
            }
        }

        return new AnimControlTrackData
        {
            Group = group,
            Track = track,
            Keys = keys,
            SequencesByName = sequences,
        };
    }

    private static float TimeComparisonKey(this AnimControlKey key) => key.StartTime;

    /// <summary>
    /// Samples a Camera_World boom AnimSequence's Root bone at <paramref name="sequenceTime"/>
    /// into a UE3 camera world <see cref="CameraOrigin"/>.
    /// In Mass Effect's Camera_World boom rig, the Root bone looks down local -Z with -Y up.
    /// </summary>
    public static bool TrySampleCameraBoomOrigin(AnimSequence sequence, float sequenceTime, out CameraOrigin origin)
    {
        origin = default;
        if (sequence is null || sequence.RawAnimationData is not { Count: > 0 } || sequence.SequenceLength <= 0f)
        {
            return false;
        }

        // Camera_World AnimSets contain a single "Root" track (or index 0).
        int trackIndex = 0;
        if (sequence.Bones is { Count: > 0 })
        {
            int rootIdx = sequence.Bones.FindIndex(b => b.Equals("Root", StringComparison.OrdinalIgnoreCase));
            if (rootIdx >= 0 && rootIdx < sequence.RawAnimationData.Count)
            {
                trackIndex = rootIdx;
            }
        }

        AnimTrack track = sequence.RawAnimationData[trackIndex];
        float fracFrame = sequence.NumFrames > 1
            ? Math.Clamp(sequenceTime / sequence.SequenceLength, 0f, 1f) * (sequence.NumFrames - 1)
            : 0f;

        Vector3 position = SamplePositions(track.Positions, fracFrame);
        Quaternion orientation = SampleRotations(track.Rotations, fracFrame);

        // Camera_World Root bone frame: local -Z is camera forward (+X in UE3 camera actor),
        // local -Y is camera up (+Z in UE3 camera actor), local -X is camera right (+Y in UE3 camera actor).
        Matrix4x4 boneRot = Matrix4x4.CreateFromQuaternion(orientation);
        Vector3 forward = -new Vector3(boneRot.M31, boneRot.M32, boneRot.M33);
        Vector3 up = -new Vector3(boneRot.M21, boneRot.M22, boneRot.M23);
        Vector3 right = Vector3.Cross(up, forward);
        if (right.LengthSquared() > 1e-8f)
        {
            right = Vector3.Normalize(right);
            forward = Vector3.Normalize(forward);
            up = Vector3.Normalize(Vector3.Cross(forward, right));
        }

        Matrix4x4 cameraBasis = new(
            forward.X, forward.Y, forward.Z, 0f,
            right.X, right.Y, right.Z, 0f,
            up.X, up.Y, up.Z, 0f,
            0f, 0f, 0f, 1f);
        Quaternion camQuat = Quaternion.CreateFromRotationMatrix(cameraBasis);
        origin = new CameraOrigin(position, Rotator.FromQuaternion(camQuat).GetDegreesVector());
        return true;
    }

    private static Vector3 SamplePositions(List<Vector3> keys, float fracFrame)
    {
        if (keys is not { Count: > 0 }) return Vector3.Zero;
        if (keys.Count == 1) return keys[0];
        float scaled = Math.Clamp(fracFrame, 0f, keys.Count - 1);
        int i0 = (int)MathF.Floor(scaled);
        int i1 = Math.Min(i0 + 1, keys.Count - 1);
        float alpha = scaled - i0;
        return Vector3.Lerp(keys[i0], keys[i1], alpha);
    }

    private static Quaternion SampleRotations(List<Quaternion> keys, float fracFrame)
    {
        if (keys is not { Count: > 0 }) return Quaternion.Identity;
        if (keys.Count == 1)
        {
            return keys[0].LengthSquared() > 1e-8f ? Quaternion.Normalize(keys[0]) : Quaternion.Identity;
        }
        float scaled = Math.Clamp(fracFrame, 0f, keys.Count - 1);
        int i0 = (int)MathF.Floor(scaled);
        int i1 = Math.Min(i0 + 1, keys.Count - 1);
        float alpha = scaled - i0;
        Quaternion q0 = keys[i0].LengthSquared() > 1e-8f ? Quaternion.Normalize(keys[i0]) : Quaternion.Identity;
        Quaternion q1 = keys[i1].LengthSquared() > 1e-8f ? Quaternion.Normalize(keys[i1]) : Quaternion.Identity;
        return Quaternion.Slerp(q0, q1, alpha);
    }

    // -------------------------------------------------------------------------
    // Race-Aware Gesture Resolution (ME3_Blender me3_io/ambient.py)
    // -------------------------------------------------------------------------

    /// <summary>
    /// Extracts the Mass Effect race/rig code from a body skeletal mesh name
    /// (e.g. HMM_ARM_CTHb_MDL -> HMM, HMF_... -> HMF, ASA_... -> HMF, RPR_HSK_... -> HSK).
    /// </summary>
    public static string GetRaceCodeFromMeshName(string meshName)
    {
        if (string.IsNullOrWhiteSpace(meshName))
        {
            return null;
        }
        string[] tokens = meshName.ToUpperInvariant().Split('_');
        string code = tokens.Length > 1 && tokens[0] == "RPR" ? tokens[1] : tokens[0];
        if (code.Length != 3 || !code.All(char.IsLetter))
        {
            return null;
        }
        return code == "ASA" ? "HMF" : code;
    }

    /// <summary>
    /// Returns the expected cooked race-copy AnimSequence export name for an HMM_ gesture set
    /// on a non-HMM body (e.g. ("HMF", "HMM_DL_StandingDefault", "DL_Idle") -> "HMF_DL_StandingDefault_DL_Idle").
    /// </summary>
    public static string GetRaceCopySequenceObjectName(string raceCode, string setName, string sequenceName)
    {
        if (string.IsNullOrWhiteSpace(raceCode) || string.IsNullOrWhiteSpace(setName) || string.IsNullOrWhiteSpace(sequenceName))
        {
            return null;
        }
        string upperRace = raceCode.ToUpperInvariant();
        if (upperRace == "HMM" || !setName.StartsWith("HMM_", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        return $"{upperRace}_{setName[4..]}_{sequenceName}";
    }

    /// <summary>
    /// Resolves a gesture AnimSequence with race-copy priority, BioDynamicAnimSet search,
    /// cooked &lt;set&gt;_&lt;anim&gt; fallback, and GesturesConfig.pcc fallback.
    /// </summary>
    public static ExportEntry ResolveGestureSequence(IMEPackage package, NameReference setName,
        NameReference animationName, string raceCode, IReadOnlyList<ExportEntry> dynamicAnimSets,
        PackageCache packageCache)
    {
        if (package is null || string.IsNullOrWhiteSpace(animationName.Name)
                            || animationName.Name.Equals("None", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string setStr = string.IsNullOrWhiteSpace(setName.Name) || setName.Name.Equals("None", StringComparison.OrdinalIgnoreCase)
            ? string.Empty
            : setName.Name;
        string animStr = animationName.Name;

        // 1 & 3 (single-pass scan of conversation package): prefer race copy; remember cooked match for fallback.
        string raceCopyName = GetRaceCopySequenceObjectName(raceCode, setStr, animStr);
        string cookedName = !string.IsNullOrEmpty(setStr) ? $"{setStr}_{animStr}" : null;
        ExportEntry packageCookedFallback = null;
        if (raceCopyName is not null || cookedName is not null)
        {
            foreach (ExportEntry exp in package.Exports)
            {
                if (exp.ClassName != "AnimSequence") continue;
                string objName = exp.ObjectNameString;
                if (raceCopyName is not null && objName.Equals(raceCopyName, StringComparison.OrdinalIgnoreCase))
                {
                    return exp;
                }
                if (packageCookedFallback is null && cookedName is not null
                    && objName.Equals(cookedName, StringComparison.OrdinalIgnoreCase))
                {
                    packageCookedFallback = exp;
                }
            }
        }

        // 2. BioDynamicAnimSets matching m_nmOrigSetName (or any dynamic set if setName is empty).
        if (dynamicAnimSets is { Count: > 0 })
        {
            IEnumerable<ExportEntry> candidates = dynamicAnimSets;
            if (!string.IsNullOrEmpty(setStr))
            {
                candidates = candidates.Where(animSet =>
                    string.Equals(animSet.GetProperty<NameProperty>("m_nmOrigSetName")?.Value.Name,
                        setStr, StringComparison.OrdinalIgnoreCase));
            }
            foreach (ExportEntry animSet in candidates)
            {
                var sequences = animSet.GetProperty<ArrayProperty<ObjectProperty>>("Sequences");
                if (sequences is null) continue;
                foreach (ObjectProperty seqRef in sequences)
                {
                    ExportEntry seq = seqRef.ResolveToExport(animSet.FileRef, packageCache);
                    if (seq?.ClassName != "AnimSequence") continue;
                    string seqName = seq.GetProperty<NameProperty>("SequenceName")?.Value.Name ?? seq.ObjectName.Name;
                    if (string.Equals(seqName, animStr, StringComparison.OrdinalIgnoreCase))
                    {
                        return seq;
                    }
                }
            }
        }

        // 3. Direct cooked <set>_<anim> AnimSequence export in package.
        if (packageCookedFallback is not null)
        {
            return packageCookedFallback;
        }

        // 4. Fallback to always-loaded GesturesConfig.pcc (holds HMM_DL_StandingDefault / DL_Idle etc.).
        if (packageCache is not null && MELoadedFiles.TryGetHighestMountedFile(package.Game, "GesturesConfig.pcc", out string gesturesConfigPath))
        {
            try
            {
                IMEPackage gesturesPkg = packageCache.GetCachedPackage(gesturesConfigPath);
                if (gesturesPkg is not null && (raceCopyName is not null || cookedName is not null))
                {
                    ExportEntry gesturesCookedFallback = null;
                    foreach (ExportEntry exp in gesturesPkg.Exports)
                    {
                        if (exp.ClassName != "AnimSequence") continue;
                        string objName = exp.ObjectNameString;
                        if (raceCopyName is not null && objName.Equals(raceCopyName, StringComparison.OrdinalIgnoreCase))
                        {
                            return exp;
                        }
                        if (gesturesCookedFallback is null && cookedName is not null
                            && objName.Equals(cookedName, StringComparison.OrdinalIgnoreCase))
                        {
                            gesturesCookedFallback = exp;
                        }
                    }
                    if (gesturesCookedFallback is not null)
                    {
                        return gesturesCookedFallback;
                    }
                }
            }
            catch
            {
                // Ignore unreadable fallback package.
            }
        }

        return null;
    }

    /// <summary>
    /// Checks whether enough of an animation's bone tracks exist on a rig (prevents human standing idles
    /// from twisting non-humanoid props, mechs, shuttles, or weapons).
    /// </summary>
    public static bool AnimationFitsRig(IReadOnlyCollection<string> trackBones, IReadOnlySet<string> rigBones,
        float minFit = DefaultRigFitMin)
    {
        if (trackBones is not { Count: > 0 } || rigBones is not { Count: > 0 })
        {
            return false;
        }
        int matched = 0;
        foreach (string bone in trackBones)
        {
            if (rigBones.Contains(bone))
            {
                matched++;
            }
        }
        return (float)matched / trackBones.Count >= minFit;
    }

    // -------------------------------------------------------------------------
    // Automatic Level & Squadmate Discovery (ME3_Blender level.py & matinee.py)
    // -------------------------------------------------------------------------

    /// <summary>
    /// Automatically discovers the level backdrop PCC files associated with a conversation's
    /// package: its non-LOC parent level (BioD_* / BIOA_*), the persistent BioP_&lt;map&gt; level,
    /// and its non-LOC, non-sound streaming sub-levels (BioA_* / BioD_*).
    /// </summary>
    public static IReadOnlyList<string> DiscoverConversationLevelPaths(IMEPackage conversationPackage)
    {
        if (conversationPackage is null || string.IsNullOrWhiteSpace(conversationPackage.FilePath))
        {
            return [];
        }

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAdd(string path)
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                string full = Path.GetFullPath(path);
                if (seen.Add(full))
                {
                    result.Add(full);
                }
            }
        }

        string fileName = Path.GetFileName(conversationPackage.FilePath);
        string dir = Path.GetDirectoryName(conversationPackage.FilePath);
        MEGame game = conversationPackage.Game;

        string mainFileName = fileName.GetUnrealLocalization() != MELocalization.None
            ? fileName.StripUnrealLocalization()
            : fileName;
        string mainPath = FindPackageFile(game, mainFileName, dir);
        if (mainPath is not null)
        {
            TryAdd(mainPath);
        }

        string mainStem = Path.GetFileNameWithoutExtension(mainFileName);
        string persistentFileName = GuessPersistentLevelFileName(game, mainStem);
        string persistentPath = persistentFileName is not null ? FindPackageFile(game, persistentFileName, dir) : null;
        if (persistentPath is not null)
        {
            TryAdd(persistentPath);
        }

        // Read StreamingLevels from the persistent level (and main level if it is a hub) to find BioA_* art sublevels.
        var toInspect = new Queue<string>();
        var inspected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (persistentPath is not null) toInspect.Enqueue(persistentPath);
        if (mainPath is not null && !string.Equals(mainPath, persistentPath, StringComparison.OrdinalIgnoreCase))
            toInspect.Enqueue(mainPath);

        string mainAreaPrefix = ExtractAreaPrefix(mainStem);
        var artLevels = new List<string>();
        var designLevels = new List<string>();

        while (toInspect.Count > 0 && inspected.Count < 8)
        {
            string pkgPath = toInspect.Dequeue();
            if (!inspected.Add(pkgPath) || !File.Exists(pkgPath))
            {
                continue;
            }

            try
            {
                using IMEPackage pkg = MEPackageHandler.OpenMEPackage(pkgPath);
                foreach (ExportEntry streaming in pkg.Exports.Where(e =>
                             !e.IsDefaultObject && e.ClassName.StartsWith("LevelStreaming", StringComparison.OrdinalIgnoreCase)))
                {
                    string subName = streaming.GetProperty<NameProperty>("PackageName")?.Value.Instanced;
                    if (string.IsNullOrWhiteSpace(subName)
                        || subName.Contains("_LOC_", StringComparison.OrdinalIgnoreCase)
                        || subName.StartsWith("BioS_", StringComparison.OrdinalIgnoreCase)
                        || subName.StartsWith("BioSnd_", StringComparison.OrdinalIgnoreCase)
                        || subName.Equals("BioP_Global", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    string subPath = FindPackageFile(game, $"{subName}.pcc", dir)
                        ?? (game == MEGame.ME1 ? FindPackageFile(game, $"{subName}.sfm", dir) : null);
                    if (subPath is null)
                    {
                        continue;
                    }

                    // Prefer BioA art levels matching the area (or all BioA art levels of the map)
                    // plus the conversation's own BioD design level.
                    bool matchesArea = !string.IsNullOrEmpty(mainAreaPrefix)
                                       && subName.Contains(mainAreaPrefix, StringComparison.OrdinalIgnoreCase);
                    if (subName.StartsWith("BioA_", StringComparison.OrdinalIgnoreCase)
                        || subName.EndsWith("_ART", StringComparison.OrdinalIgnoreCase)
                        || subName.EndsWith("_LAY", StringComparison.OrdinalIgnoreCase))
                    {
                        if (matchesArea) artLevels.Insert(0, subPath);
                        else artLevels.Add(subPath);
                    }
                    else if (matchesArea)
                    {
                        designLevels.Add(subPath);
                    }
                }
            }
            catch
            {
                // Best-effort discovery; skip unreadable packages.
            }
        }

        // Add area-matching art/design levels first (cap at a sensible count so giant hubs don't overload).
        foreach (string p in artLevels.Concat(designLevels).Take(16))
        {
            TryAdd(p);
        }

        return result;
    }

    /// <summary>
    /// Attempts to find a squadmate's BioH_&lt;Name&gt;_00.pcc or BioH_&lt;Name&gt;.pcc package
    /// from installed game files when the Asset Database is unavailable or lacks a placed actor.
    /// </summary>
    public static string FindSquadmatePackagePath(MEGame game, string henchmanTag)
    {
        if (string.IsNullOrWhiteSpace(henchmanTag) || !henchmanTag.StartsWith("hench_", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string shortName = henchmanTag["hench_".Length..];
        string[] mappedNames = shortName.ToLowerInvariant() switch
        {
            "humanmale" => ["Kaidan", "BIOG_humanmale_Hench_C"],
            "humanfemale" => ["Ashley", "BIOG_humanfemale_Hench_C"],
            "turian" or "garrus" => ["Garrus", "BIOG_turian_Hench_C"],
            "asari" or "liara" => ["Liara", "BIOG_asari_Hench_C"],
            "quarian" or "tali" => ["Tali", "BIOG_quarian_Hench_C"],
            "krogan" or "wrex" => ["Wrex", "BIOG_krogan_Hench_C"],
            "professor" => ["Professor", "Mordin"],
            "vixen" => ["Vixen", "Miranda"],
            "leading" => ["Leading", "Jacob"],
            "mystic" => ["Mystic", "Samara"],
            "thief" => ["Thief", "Kasumi"],
            "veteran" => ["Veteran", "Zaeed"],
            "grunt" => ["Grunt"],
            "geth" => ["Geth", "Legion"],
            "assassin" => ["Assassin", "Thane"],
            "convict" => ["Convict", "Jack"],
            "edi" => ["EDI"],
            "prothean" => ["Prothean"],
            "marine" => ["Marine", "James"],
            _ => [shortName],
        };

        foreach (string name in mappedNames)
        {
            string[] candidates = name.StartsWith("BIOG_", StringComparison.OrdinalIgnoreCase)
                ? [$"{name}.pcc"]
                : [$"BioH_{name}_00.pcc", $"BioH_{name}.pcc", $"BioH_{name}_01.pcc"];
            foreach (string fileName in candidates)
            {
                if (MELoadedFiles.TryGetHighestMountedFile(game, fileName, out string path) && File.Exists(path))
                {
                    return path;
                }
            }
        }
        return null;
    }

    /// <summary>
    /// Derives candidate BioWare cooked package filenames for a character skeletal mesh name
    /// (e.g. "HMF_ARM_CTHb_MDL" -> "BIOG_HMF_ARM_CTH_R.pcc",
    /// "HMF_HED_PROShepard_MDL" -> "BIOG_HMF_HED_PROShepard_R.pcc").
    /// </summary>
    public static IReadOnlyList<string> GetCandidateMeshPackageNames(string meshName)
    {
        if (string.IsNullOrWhiteSpace(meshName))
        {
            return [];
        }

        string stem = meshName.Trim();
        if (stem.EndsWith("_MDL", StringComparison.OrdinalIgnoreCase))
        {
            stem = stem[..^4];
        }

        string[] tokens = stem.Split('_', StringSplitOptions.RemoveEmptyEntries);
        var candidates = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string name)
        {
            if (seen.Add(name))
            {
                candidates.Add(name);
            }
        }

        if (tokens.Length >= 3)
        {
            string t2 = tokens[2];
            // Outfit/armor variants append a single lowercase letter after an uppercase group code (e.g. CTHb -> CTH, LGTa -> LGT).
            if (t2.Length >= 4 && char.IsLower(t2[^1]) && char.IsUpper(t2[^2]))
            {
                string trimmedPrefix = $"BIOG_{tokens[0]}_{tokens[1]}_{t2[..^1]}_R";
                Add($"{trimmedPrefix}.pcc");
                Add($"{trimmedPrefix}.upk");
            }
            string exactPrefix = $"BIOG_{tokens[0]}_{tokens[1]}_{t2}_R";
            Add($"{exactPrefix}.pcc");
            Add($"{exactPrefix}.upk");
        }
        if (tokens.Length >= 2)
        {
            Add($"BIOG_{tokens[0]}_{tokens[1]}_R.pcc");
        }
        Add("SFXGame.pcc");
        return candidates;
    }

    public static IReadOnlyList<string> GetFallbackPlayerBodyMeshNames(bool isFemale) => isFemale
        ? ["HMF_ARM_CTHb_MDL", "HMF_ARM_CTHa_MDL", "HMF_ARM_LGTa_MDL", "HMF_ARM_SHPa_MDL"]
        : ["HMM_ARM_CTHb_MDL", "HMM_ARM_CTHa_MDL", "HMM_ARM_LGTa_MDL", "HMM_ARM_SHPa_MDL"];

    private static string FindPackageFile(MEGame game, string fileName, string preferredDir)
    {
        if (!string.IsNullOrWhiteSpace(preferredDir))
        {
            string sibling = Path.Combine(preferredDir, fileName);
            if (File.Exists(sibling))
            {
                return sibling;
            }
        }
        if (MELoadedFiles.TryGetHighestMountedFile(game, fileName, out string mounted) && File.Exists(mounted))
        {
            return mounted;
        }
        return null;
    }

    private static string GuessPersistentLevelFileName(MEGame game, string stem)
    {
        if (string.IsNullOrWhiteSpace(stem))
        {
            return null;
        }
        if (stem.StartsWith("BioP_", StringComparison.OrdinalIgnoreCase))
        {
            return $"{stem}.pcc";
        }
        string[] parts = stem.Split('_');
        if (game.IsGame1())
        {
            // LE1/ME1: BIOA_NOR10_01_DSG -> BIOA_NOR10.pcc or BIOA_NOR00.pcc
            if (parts.Length >= 2 && parts[0].Equals("BIOA", StringComparison.OrdinalIgnoreCase))
            {
                return $"{parts[0]}_{parts[1]}.pcc";
            }
            return null;
        }
        if (parts.Length >= 2)
        {
            return $"BioP_{parts[1]}.pcc";
        }
        return null;
    }

    private static string ExtractAreaPrefix(string stem)
    {
        if (string.IsNullOrWhiteSpace(stem))
        {
            return null;
        }
        // BioD_Nor_200 -> Nor_200; BioD_CitHub_Dock -> CitHub_Dock
        string[] parts = stem.Split('_');
        if (parts.Length >= 3)
        {
            return $"{parts[1]}_{parts[2]}";
        }
        return parts.Length >= 2 ? parts[1] : null;
    }

    private static ExportEntry ResolveExport(IEntry entry, PackageCache cache) => entry switch
    {
        ExportEntry export => export,
        ImportEntry import => EntryImporter.ResolveImport(import, cache),
        _ => null
    };
}
