using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LegendaryExplorer.Misc;
using LegendaryExplorerCore.Misc;
using Newtonsoft.Json;

namespace LegendaryExplorer.Tools.InterpEditor;

public static class SavedCameraPresetManager
{
    private const int CurrentVersion = 1;
    private static string StoragePath => Path.Combine(AppDirectories.AppDataFolder, "CameraTrackMovePresets.json");

    public static ObservableCollectionExtended<CameraPreset> Presets { get; } = [];

    static SavedCameraPresetManager()
    {
        Presets.ReplaceAll(ReadCollection(StoragePath));
    }

    public static bool ContainsName(string name) =>
        Presets.Any(preset => string.Equals(preset.Name, name, StringComparison.OrdinalIgnoreCase));

    public static void Add(CameraPreset preset)
    {
        ValidatePreset(preset);
        if (ContainsName(preset.Name))
        {
            throw new InvalidOperationException($"A saved camera preset named '{preset.Name}' already exists.");
        }

        Presets.Add(preset);
        Save();
    }

    public static void Delete(CameraPreset preset)
    {
        if (preset is not null && Presets.Remove(preset))
        {
            Save();
        }
    }

    public static (int Added, int Replaced, int Skipped) Merge(IEnumerable<CameraPreset> importedPresets,
        bool replaceDuplicates)
    {
        int added = 0;
        int replaced = 0;
        int skipped = 0;
        var indexByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < Presets.Count; i++)
        {
            indexByName.TryAdd(Presets[i].Name, i);
        }

        foreach (CameraPreset importedPreset in importedPresets)
        {
            ValidatePreset(importedPreset);
            if (!indexByName.TryGetValue(importedPreset.Name, out int existingIndex))
            {
                indexByName[importedPreset.Name] = Presets.Count;
                Presets.Add(importedPreset);
                added++;
            }
            else if (replaceDuplicates)
            {
                Presets[existingIndex] = importedPreset;
                replaced++;
            }
            else
            {
                skipped++;
            }
        }

        if (added > 0 || replaced > 0)
        {
            Save();
        }
        return (added, replaced, skipped);
    }

    public static IReadOnlyList<CameraPreset> ReadCollection(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return [];
            }

            var file = JsonConvert.DeserializeObject<SavedCameraPresetFile>(File.ReadAllText(path));
            if (file is null || file.Version != CurrentVersion || file.Presets is null)
            {
                return [];
            }

            return file.Presets.Where(IsValidPreset)
                .GroupBy(preset => preset.Name, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.Last())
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
        catch (JsonException)
        {
            return [];
        }
    }

    public static void Export(string path) => WriteCollection(path, Presets);

    private static void Save() => WriteCollection(StoragePath, Presets);

    private static void WriteCollection(string path, IEnumerable<CameraPreset> presets)
    {
        string directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var file = new SavedCameraPresetFile
        {
            Version = CurrentVersion,
            Presets = presets.ToList()
        };
        string tempPath = path + ".tmp";
        File.WriteAllText(tempPath, JsonConvert.SerializeObject(file, Formatting.Indented));
        File.Move(tempPath, path, overwrite: true);
    }

    private static void ValidatePreset(CameraPreset preset)
    {
        if (!IsValidPreset(preset))
        {
            throw new InvalidDataException("Saved camera presets require a name and at least one valid local TrackMove key.");
        }
    }

    private static bool IsValidPreset(CameraPreset preset) =>
        preset is { IsSavedTrackMove: true }
        && !string.IsNullOrWhiteSpace(preset.Name)
        && preset.LocalKeys.All(key => float.IsFinite(key.TimeOffset)
            && IsFinite(key.LocalPosition) && IsFinite(key.LocalRotation)
            && IsFinite(key.PositionArriveTangent) && IsFinite(key.PositionLeaveTangent)
            && IsFinite(key.RotationArriveTangent) && IsFinite(key.RotationLeaveTangent));

    private static bool IsFinite(System.Numerics.Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    private sealed class SavedCameraPresetFile
    {
        public int Version { get; set; }
        public List<CameraPreset> Presets { get; set; } = [];
    }
}

public static class SavedMulticamCameraPresetManager
{
    private const int CurrentVersion = 1;
    private static string StoragePath => Path.Combine(AppDirectories.AppDataFolder, "MulticamDirectorPresets.json");

    public static ObservableCollectionExtended<MulticamCameraPreset> Presets { get; } = [];

    static SavedMulticamCameraPresetManager()
    {
        Presets.ReplaceAll(ReadCollection(StoragePath));
    }

    public static bool ContainsName(string name) =>
        Presets.Any(preset => string.Equals(preset.Name, name, StringComparison.OrdinalIgnoreCase));

    public static void Add(MulticamCameraPreset preset)
    {
        ValidatePreset(preset);
        if (ContainsName(preset.Name))
        {
            throw new InvalidOperationException($"A saved multicam preset named '{preset.Name}' already exists.");
        }

        Presets.Add(preset with { IsBuiltIn = false });
        Save();
    }

    public static void Delete(MulticamCameraPreset preset)
    {
        if (preset is not null && Presets.Remove(preset))
        {
            Save();
        }
    }

    public static (int Added, int Replaced, int Skipped) Merge(IEnumerable<MulticamCameraPreset> importedPresets,
        bool replaceDuplicates)
    {
        int added = 0;
        int replaced = 0;
        int skipped = 0;
        var indexByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < Presets.Count; i++)
        {
            indexByName.TryAdd(Presets[i].Name, i);
        }

        foreach (MulticamCameraPreset importedPreset in importedPresets)
        {
            ValidatePreset(importedPreset);
            MulticamCameraPreset preset = importedPreset with { IsBuiltIn = false };
            if (!indexByName.TryGetValue(preset.Name, out int existingIndex))
            {
                indexByName[preset.Name] = Presets.Count;
                Presets.Add(preset);
                added++;
            }
            else if (replaceDuplicates)
            {
                Presets[existingIndex] = preset;
                replaced++;
            }
            else
            {
                skipped++;
            }
        }

        if (added > 0 || replaced > 0)
        {
            Save();
        }
        return (added, replaced, skipped);
    }

    public static IReadOnlyList<MulticamCameraPreset> ReadCollection(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return [];
            }

            var file = JsonConvert.DeserializeObject<SavedMulticamCameraPresetFile>(File.ReadAllText(path));
            if (file is null || file.Version != CurrentVersion || file.Presets is null)
            {
                return [];
            }

            return file.Presets.Where(IsValidPreset)
                .GroupBy(preset => preset.Name, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.Last() with { IsBuiltIn = false })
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
        catch (JsonException)
        {
            return [];
        }
    }

    public static void Export(string path) => WriteCollection(path, Presets);

    private static void Save() => WriteCollection(StoragePath, Presets);

    private static void WriteCollection(string path, IEnumerable<MulticamCameraPreset> presets)
    {
        string directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var file = new SavedMulticamCameraPresetFile
        {
            Version = CurrentVersion,
            Presets = presets.Select(preset => preset with { IsBuiltIn = false }).ToList()
        };
        string tempPath = path + ".tmp";
        File.WriteAllText(tempPath, JsonConvert.SerializeObject(file, Formatting.Indented));
        File.Move(tempPath, path, overwrite: true);
    }

    private static void ValidatePreset(MulticamCameraPreset preset)
    {
        if (!IsValidPreset(preset))
        {
            throw new InvalidDataException("Multicam presets require a name, a positive duration, at least two camera groups, and valid Director and camera keys.");
        }
    }

    private static bool IsValidPreset(MulticamCameraPreset preset)
    {
        if (preset is null || string.IsNullOrWhiteSpace(preset.Name) || !float.IsFinite(preset.Duration)
            || preset.Duration <= 0 || preset.CameraGroups is not { Count: >= 2 }
            || preset.DirectorKeys is not { Count: >= 2 })
        {
            return false;
        }

        var groupNames = preset.CameraGroups
            .Where(group => !string.IsNullOrWhiteSpace(group.GroupName))
            .Select(group => group.GroupName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return groupNames.Count >= 2
            && preset.DirectorKeys.All(key => IsValidTime(key.TimeOffset, preset.Duration)
                && groupNames.Contains(key.GroupName))
            && preset.CameraGroups.All(group => group.TrackMoveKeys is { Count: > 0 }
                && group.TrackMoveKeys.All(key => IsValidTime(key.TimeOffset, preset.Duration)
                    && IsFinite(key.LocalPosition) && IsFinite(key.LocalRotation))
                && (group.FovKeys is null || group.FovKeys.All(key => IsValidTime(key.TimeOffset, preset.Duration)
                    && float.IsFinite(key.Value) && float.IsFinite(key.ArriveTangent) && float.IsFinite(key.LeaveTangent))));
    }

    private static bool IsValidTime(float time, float duration) =>
        float.IsFinite(time) && time >= 0 && time <= duration + 0.001f;

    private static bool IsFinite(System.Numerics.Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    private sealed class SavedMulticamCameraPresetFile
    {
        public int Version { get; set; }
        public List<MulticamCameraPreset> Presets { get; set; } = [];
    }
}
