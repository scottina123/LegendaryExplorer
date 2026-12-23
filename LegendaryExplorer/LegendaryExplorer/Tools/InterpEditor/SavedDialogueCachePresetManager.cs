using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using LegendaryExplorer.Misc;
using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorer.UserControls.ExportLoaderControls;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using Newtonsoft.Json;

namespace LegendaryExplorer.Tools.InterpEditor;

public static class SavedDialogueCachePresetManager
{
    private const int CurrentVersion = 14;
    private const int JsonBufferSize = 64 * 1024;
    public static string StorageDirectory => Path.Combine(AppDirectories.AppDataFolder, "DialogueConversationCaches");

    public static IReadOnlyList<DialogueCachePreset> LoadAll()
    {
        try
        {
            if (!Directory.Exists(StorageDirectory))
            {
                return [];
            }

            return Directory.EnumerateFiles(StorageDirectory, "*.json", SearchOption.TopDirectoryOnly)
                .Select(TryRead)
                .Where(preset => preset is not null)
                .OrderByDescending(preset => preset.SavedUtc)
                .ToArray();
        }
        catch (IOException)
        {
            return [];
        }
        catch (UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>
    /// Reads only the small header at the beginning of each cache file. Actor construction and
    /// per-node playback data can be several megabytes and are loaded only after a preset is chosen.
    /// </summary>
    public static IReadOnlyList<DialogueCachePreset> LoadHeaders()
    {
        try
        {
            if (!Directory.Exists(StorageDirectory))
            {
                return [];
            }

            return Directory.EnumerateFiles(StorageDirectory, "*.json", SearchOption.TopDirectoryOnly)
                .Select(TryReadHeader)
                .Where(preset => preset is not null)
                .OrderByDescending(preset => preset.SavedUtc)
                .ToArray();
        }
        catch (IOException)
        {
            return [];
        }
        catch (UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>
    /// Loads the complete cache represented by a metadata-only header. Complete presets are returned
    /// unchanged so callers can use this at the selection boundary without special casing.
    /// </summary>
    public static DialogueCachePreset Load(DialogueCachePreset preset)
    {
        if (preset is null || !preset.IsMetadataOnly)
        {
            return preset;
        }

        string path = string.IsNullOrWhiteSpace(preset.CacheFilePath)
            ? Path.Combine(StorageDirectory, $"{preset.Id:N}.json")
            : preset.CacheFilePath;
        return TryRead(path);
    }

    public static DialogueCachePreset Save(DialogueCachePreset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        if (string.IsNullOrWhiteSpace(preset.Label)
            || string.IsNullOrWhiteSpace(preset.SourceFilePath)
            || string.IsNullOrWhiteSpace(preset.DialogueName)
            || preset.Nodes.Count == 0)
        {
            throw new InvalidDataException("Dialogue cache presets require a label, source package, dialogue, and cached nodes.");
        }

        preset.Id = preset.Id == Guid.Empty ? Guid.NewGuid() : preset.Id;
        preset.Version = CurrentVersion;
        preset.Label = preset.Label.Trim();
        preset.SavedUtc = DateTime.UtcNow;
        preset.CachedNodeCount = preset.Nodes.Count;
        Directory.CreateDirectory(StorageDirectory);
        string path = Path.Combine(StorageDirectory, $"{preset.Id:N}.json");
        string temporaryPath = path + ".tmp";
        using (var stream = new FileStream(temporaryPath, FileMode.Create, FileAccess.Write, FileShare.None,
                   JsonBufferSize, FileOptions.SequentialScan))
        using (var textWriter = new StreamWriter(stream, new System.Text.UTF8Encoding(false), JsonBufferSize))
        using (var jsonWriter = new JsonTextWriter(textWriter) { Formatting = Formatting.Indented })
        {
            JsonSerializer.CreateDefault().Serialize(jsonWriter, preset);
        }
        File.Move(temporaryPath, path, true);
        preset.CacheFilePath = path;
        preset.IsMetadataOnly = false;
        return preset;
    }

    public static void Delete(DialogueCachePreset preset)
    {
        if (preset is null)
        {
            return;
        }

        string path = string.IsNullOrWhiteSpace(preset.CacheFilePath)
            ? Path.Combine(StorageDirectory, $"{preset.Id:N}.json")
            : preset.CacheFilePath;
        string root = Path.GetFullPath(StorageDirectory).TrimEnd(Path.DirectorySeparatorChar)
                      + Path.DirectorySeparatorChar;
        string target = Path.GetFullPath(path);
        if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Refusing to delete a dialogue cache outside the cache preset directory.");
        }
        if (File.Exists(target))
        {
            File.Delete(target);
        }
    }

    private static DialogueCachePreset TryRead(string path)
    {
        try
        {
            DialogueCachePreset preset;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
                       JsonBufferSize, FileOptions.SequentialScan))
            using (var textReader = new StreamReader(stream, System.Text.Encoding.UTF8, true, JsonBufferSize))
            using (var jsonReader = new JsonTextReader(textReader))
            {
                preset = JsonSerializer.CreateDefault().Deserialize<DialogueCachePreset>(jsonReader);
            }
            if (preset is null || preset.Version != CurrentVersion || preset.Id == Guid.Empty
                || string.IsNullOrWhiteSpace(preset.Label) || preset.Nodes is not { Count: > 0 })
            {
                return null;
            }
            preset.LevelPaths ??= [];
            preset.HenchmanAssignments ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            preset.Actors ??= [];
            foreach (DialogueActorConstructionCache actor in preset.Actors)
            {
                actor.Meshes ??= [];
                foreach (DialogueActorMeshCache mesh in actor.Meshes)
                {
                    mesh.MaterialOverrides ??= [];
                }
            }
            foreach (DialogueCacheNodePreset node in preset.Nodes)
            {
                node.SceneShopSelections ??= [];
                node.SceneShopVariants ??= [];
                foreach (DialogueCacheNodePreset variant in node.SceneShopVariants)
                {
                    variant.SceneShopSelections ??= [];
                    variant.SceneShopVariants = [];
                }
            }
            preset.CachedNodeCount = preset.Nodes.Count;
            preset.CacheFilePath = path;
            preset.IsMetadataOnly = false;
            return preset;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static DialogueCachePreset TryReadHeader(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                JsonBufferSize, FileOptions.SequentialScan);
            using var textReader = new StreamReader(stream, System.Text.Encoding.UTF8, true, JsonBufferSize);
            using var reader = new JsonTextReader(textReader);
            JsonSerializer serializer = JsonSerializer.CreateDefault();
            var preset = new DialogueCachePreset
            {
                CachedNodeCount = -1,
                CacheFilePath = path,
                IsMetadataOnly = true,
            };

            if (!reader.Read() || reader.TokenType != JsonToken.StartObject)
            {
                return null;
            }

            while (reader.Read() && reader.TokenType != JsonToken.EndObject)
            {
                if (reader.TokenType != JsonToken.PropertyName)
                {
                    continue;
                }

                string propertyName = (string)reader.Value;
                if (!reader.Read())
                {
                    return null;
                }

                // Saved caches serialize these large properties after all compatibility metadata.
                // Stop here rather than scanning megabytes of vertex, curve, and gesture snapshots.
                if (propertyName is nameof(DialogueCachePreset.Actors) or nameof(DialogueCachePreset.Nodes))
                {
                    break;
                }

                switch (propertyName)
                {
                    case nameof(DialogueCachePreset.Version):
                        preset.Version = serializer.Deserialize<int>(reader);
                        break;
                    case nameof(DialogueCachePreset.Id):
                        preset.Id = serializer.Deserialize<Guid>(reader);
                        break;
                    case nameof(DialogueCachePreset.Label):
                        preset.Label = serializer.Deserialize<string>(reader);
                        break;
                    case nameof(DialogueCachePreset.SourceFilePath):
                        preset.SourceFilePath = serializer.Deserialize<string>(reader);
                        break;
                    case nameof(DialogueCachePreset.PccName):
                        preset.PccName = serializer.Deserialize<string>(reader);
                        break;
                    case nameof(DialogueCachePreset.DialogueName):
                        preset.DialogueName = serializer.Deserialize<string>(reader);
                        break;
                    case nameof(DialogueCachePreset.DialogueExportPath):
                        preset.DialogueExportPath = serializer.Deserialize<string>(reader);
                        break;
                    case nameof(DialogueCachePreset.DialogueUIndex):
                        preset.DialogueUIndex = serializer.Deserialize<int>(reader);
                        break;
                    case nameof(DialogueCachePreset.Game):
                        preset.Game = serializer.Deserialize<MEGame>(reader);
                        break;
                    case nameof(DialogueCachePreset.SavedUtc):
                        preset.SavedUtc = serializer.Deserialize<DateTime>(reader);
                        break;
                    case nameof(DialogueCachePreset.SourceLastWriteUtc):
                        preset.SourceLastWriteUtc = serializer.Deserialize<DateTime>(reader);
                        break;
                    case nameof(DialogueCachePreset.SourceFileSize):
                        preset.SourceFileSize = serializer.Deserialize<long>(reader);
                        break;
                    case nameof(DialogueCachePreset.StartNodeIsReply):
                        preset.StartNodeIsReply = serializer.Deserialize<bool>(reader);
                        break;
                    case nameof(DialogueCachePreset.StartNodeIndex):
                        preset.StartNodeIndex = serializer.Deserialize<int>(reader);
                        break;
                    case nameof(DialogueCachePreset.PlayerGender):
                        preset.PlayerGender = serializer.Deserialize<CurveEditor3D.DialoguePreviewPlayerGender>(reader);
                        break;
                    case nameof(DialogueCachePreset.CachedNodeCount):
                        preset.CachedNodeCount = serializer.Deserialize<int>(reader);
                        break;
                    case nameof(DialogueCachePreset.LevelPaths):
                        preset.LevelPaths = serializer.Deserialize<List<string>>(reader) ?? [];
                        break;
                    case nameof(DialogueCachePreset.HenchmanAssignments):
                        preset.HenchmanAssignments = serializer.Deserialize<Dictionary<string, string>>(reader)
                                                     ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        break;
                    default:
                        reader.Skip();
                        break;
                }
            }

            return preset.Version == CurrentVersion && preset.Id != Guid.Empty
                   && !string.IsNullOrWhiteSpace(preset.Label)
                ? preset
                : null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

public sealed class DialogueCachePreset
{
    public int Version { get; set; }
    public Guid Id { get; set; }
    public string Label { get; set; }
    public string SourceFilePath { get; set; }
    public string PccName { get; set; }
    public string DialogueName { get; set; }
    public string DialogueExportPath { get; set; }
    public int DialogueUIndex { get; set; }
    public MEGame Game { get; set; }
    public DateTime SavedUtc { get; set; }
    public DateTime SourceLastWriteUtc { get; set; }
    public long SourceFileSize { get; set; }
    public bool StartNodeIsReply { get; set; }
    public int StartNodeIndex { get; set; }
    public CurveEditor3D.DialoguePreviewPlayerGender PlayerGender { get; set; }
    public int CachedNodeCount { get; set; }
    public List<string> LevelPaths { get; set; } = [];
    public Dictionary<string, string> HenchmanAssignments { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);
    public List<DialogueActorConstructionCache> Actors { get; set; } = [];
    public List<DialogueCacheNodePreset> Nodes { get; set; } = [];

    [JsonIgnore]
    public string CacheFilePath { get; set; }
    [JsonIgnore]
    public bool IsMetadataOnly { get; set; }
    [JsonIgnore]
    public int NodeCount => Nodes is { Count: > 0 } ? Nodes.Count : Math.Max(0, CachedNodeCount);
    [JsonIgnore]
    public string SavedDisplay => SavedUtc.ToLocalTime().ToString("g");
    [JsonIgnore]
    public string Details => $"{PccName}  |  {DialogueName}  |  {NodeCount} node(s)  |  {LevelPaths.Count} level(s)";
}

public sealed class DialogueActorConstructionCache
{
    public string ActorTag { get; set; }
    public PackageExportReference SourceActor { get; set; }
    public PackageExportReference FaceFxAsset { get; set; }
    public List<DialogueActorMeshCache> Meshes { get; set; } = [];
}

public sealed class DialogueActorMeshCache
{
    public PreviewActorModelComponent Component { get; set; }
    public string SlotName { get; set; }
    public PackageExportReference ComponentExport { get; set; }
    public PackageExportReference MeshExport { get; set; }
    public List<PackageExportReference> MaterialOverrides { get; set; } = [];
    public PackageExportReference MorphHead { get; set; }
    public bool UseStoredMorphLods { get; set; }
    public DialogueMatrixCache LocalTransform { get; set; }
}

public sealed class DialogueCacheNodePreset
{
    public bool IsReply { get; set; }
    public int NodeIndex { get; set; }
    public int LineStrRef { get; set; }
    public List<PackageExportReference> InterpDatas { get; set; } = [];
    public List<PackageExportReference> SceneShopSelections { get; set; } = [];
    public List<DialogueCacheNodePreset> SceneShopVariants { get; set; } = [];
    public PackageExportReference PrimaryTrackMove { get; set; }
    public List<DialogueTrackMoveCache> TrackMoves { get; set; } = [];
    public List<PackageExportReference> ExtraTrackMoves { get; set; } = [];
    public List<DialogueDirectorCache> DirectorTracks { get; set; } = [];
    public List<PackageExportReference> CameraTracks { get; set; } = [];
    public List<DialogueGestureTrackCache> GestureTracks { get; set; } = [];
    public Dictionary<string, PackageExportReference> ActorTrackAssignments { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, PackageExportReference> ActorGestureAssignments { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);
    public List<DialogueDirectionTrackCache> DirectionTracks { get; set; } = [];
    public List<DialogueFaceOnlyVoCache> FaceOnlyVoEvents { get; set; } = [];
    public PackageExportReference DialogueAudio { get; set; }
    public Dictionary<string, DialogueOriginCache> StartActorOrigins { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, DialogueOriginCache> EndActorOrigins { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, DialogueOriginCache> ActorOriginOverrides { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, List<DialogueMatrixCache>> StartActorGesturePoses { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, List<DialogueMatrixCache>> EndActorGesturePoses { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);
    public bool HasPendingPreviewChanges { get; set; }
}

public sealed class DialogueTrackMoveCache
{
    public string DisplayName { get; set; }
    public string TabDisplayName { get; set; }
    public PackageExportReference Group { get; set; }
    public PackageExportReference TrackMove { get; set; }
    public CurveEditor3DModelSnapshot Model { get; set; }
    public PackageExportReference FovExport { get; set; }
    public CurveEditor3DFovModelSnapshot FovModel { get; set; }
}

public sealed class DialogueDirectorCache
{
    public string DisplayName { get; set; }
    public PackageExportReference DirectorTrack { get; set; }
    public List<DialogueDirectorCutCache> Cuts { get; set; } = [];
}

public sealed class DialogueDirectorCutCache
{
    public float Time { get; set; }
    public string GroupName { get; set; }
    public PackageExportReference CameraTrack { get; set; }
    public PackageExportReference SwitchCameraTrack { get; set; }
    public string CameraActorTag { get; set; }
    public PackageExportReference CameraActor { get; set; }
    public DialogueOriginCache FallbackOrigin { get; set; }
    public float? FallbackFovDegrees { get; set; }
}

public sealed class DialogueGestureTrackCache
{
    public string DisplayName { get; set; }
    public string Status { get; set; }
    public PackageExportReference Group { get; set; }
    public PackageExportReference Track { get; set; }
    public DialogueGestureStartingPoseCache StartingPose { get; set; }
    public List<DialogueGestureClipCache> Timeline { get; set; } = [];
}

public sealed class DialogueGestureStartingPoseCache
{
    public PackageExportReference Animation { get; set; }
    public DialogueGestureSettingsCache Settings { get; set; }
}

public sealed class DialogueGestureSettingsCache
{
    public float PlayRate { get; set; } = 1;
    public float StartOffset { get; set; }
    public float EndOffset { get; set; }
    public float StartBlendDuration { get; set; }
    public float EndBlendDuration { get; set; }
    public float Weight { get; set; } = 1;
    public float TransitionBlendTime { get; set; }
    public bool InvalidData { get; set; }
    public bool OneShotAnimation { get; set; }
    public bool ChainToPrevious { get; set; }
    public bool PlayUntilNext { get; set; }
    public bool TerminateAllGestures { get; set; }
    public bool UseDynamicAnimationSets { get; set; }
    public bool SnapToPose { get; set; }
    public string PoseFilter { get; set; }
    public string Pose { get; set; }
    public string GestureFilter { get; set; }
    public string Gesture { get; set; }
    public string ChainedGestures { get; set; }
}

public sealed class DialogueGestureClipCache
{
    public PackageExportReference Animation { get; set; }
    public float StartTime { get; set; }
    public float EndTime { get; set; }
    public float AnimationStartTime { get; set; }
    public float AnimationEndTime { get; set; }
    public float PlayRate { get; set; } = 1;
    public float BlendInDuration { get; set; }
    public float BlendOutDuration { get; set; }
    public float Weight { get; set; } = 1;
    public bool Loop { get; set; }
    public bool IsBaseLayer { get; set; }
    public bool IsTransition { get; set; }
    public bool UseMotionBoneMask { get; set; }
}

public sealed class DialogueDirectionTrackCache
{
    public string ActorTag { get; set; }
    public bool IsLookAt { get; set; }
    public List<DialogueDirectionKeyCache> Keys { get; set; } = [];
}

public sealed class DialogueDirectionKeyCache
{
    public float Time { get; set; }
    public bool Enabled { get; set; }
    public string TargetActorTag { get; set; }
    public string TargetStageNode { get; set; }
    public float OrientationOffset { get; set; }
}

public sealed class DialogueFaceOnlyVoCache
{
    public float StartTime { get; set; }
    public PackageExportReference Track { get; set; }
    public PackageExportReference Group { get; set; }
    public bool NodeIsReply { get; set; }
    public int NodeIndex { get; set; }
    public int LineStrRef { get; set; }
    public string ActorTag { get; set; }
}

public sealed class PackageExportReference
{
    public string PackagePath { get; set; }
    public int UIndex { get; set; }
    public string InstancedFullPath { get; set; }
    public string ClassName { get; set; }
}

public sealed class DialogueOriginCache
{
    public Vector3 Location { get; set; }
    public Vector3 Rotation { get; set; }
}

public sealed class DialogueMatrixCache
{
    public float M11 { get; set; }
    public float M12 { get; set; }
    public float M13 { get; set; }
    public float M14 { get; set; }
    public float M21 { get; set; }
    public float M22 { get; set; }
    public float M23 { get; set; }
    public float M24 { get; set; }
    public float M31 { get; set; }
    public float M32 { get; set; }
    public float M33 { get; set; }
    public float M34 { get; set; }
    public float M41 { get; set; }
    public float M42 { get; set; }
    public float M43 { get; set; }
    public float M44 { get; set; }

    public static DialogueMatrixCache FromMatrix(Matrix4x4 matrix) => new()
    {
        M11 = matrix.M11, M12 = matrix.M12, M13 = matrix.M13, M14 = matrix.M14,
        M21 = matrix.M21, M22 = matrix.M22, M23 = matrix.M23, M24 = matrix.M24,
        M31 = matrix.M31, M32 = matrix.M32, M33 = matrix.M33, M34 = matrix.M34,
        M41 = matrix.M41, M42 = matrix.M42, M43 = matrix.M43, M44 = matrix.M44,
    };

    public Matrix4x4 ToMatrix() => new(
        M11, M12, M13, M14,
        M21, M22, M23, M24,
        M31, M32, M33, M34,
        M41, M42, M43, M44);
}
