using System;
using System.Collections.Generic;
using System.IO;
using LegendaryExplorer.Misc;
using Newtonsoft.Json;

namespace LegendaryExplorer.SharedUI.Controls;

/// <summary>
/// Persists user-authored personal notes for property and sequence-object ? info popups.
/// </summary>
public static class UserHelpNotesStore
{
    private static readonly object SyncLock = new();
    private static Dictionary<string, string> _notes;
    private static string _loadedPath;

    /// <summary>
    /// Optional path override used by automated tests so they do not modify the user's AppData file.
    /// </summary>
    internal static string StorageFilePathOverride { get; set; }

    internal static string StorageFilePath =>
        !string.IsNullOrWhiteSpace(StorageFilePathOverride)
            ? StorageFilePathOverride
            : Path.Combine(AppDirectories.AppDataFolder, "user_help_notes.json");

    public static string GetNote(string noteKey)
    {
        if (string.IsNullOrWhiteSpace(noteKey))
        {
            return string.Empty;
        }

        lock (SyncLock)
        {
            EnsureLoadedLocked();
            return _notes.TryGetValue(noteKey.Trim(), out string note) ? note : string.Empty;
        }
    }

    public static bool HasNote(string noteKey) => !string.IsNullOrWhiteSpace(GetNote(noteKey));

    public static void SetNote(string noteKey, string noteText)
    {
        if (string.IsNullOrWhiteSpace(noteKey))
        {
            return;
        }

        string normalizedKey = noteKey.Trim();
        string normalizedValue = string.IsNullOrWhiteSpace(noteText) ? string.Empty : noteText.TrimEnd();

        lock (SyncLock)
        {
            EnsureLoadedLocked();

            string existing = _notes.TryGetValue(normalizedKey, out string current) ? current : string.Empty;
            if (string.Equals(existing, normalizedValue, StringComparison.Ordinal))
            {
                return;
            }

            if (string.IsNullOrEmpty(normalizedValue))
            {
                _notes.Remove(normalizedKey);
            }
            else
            {
                _notes[normalizedKey] = normalizedValue;
            }

            SaveLocked();
        }
    }

    internal static void ReloadForTests()
    {
        lock (SyncLock)
        {
            _notes = null;
            _loadedPath = null;
        }
    }

    private static void EnsureLoadedLocked()
    {
        string path = StorageFilePath;
        if (_notes != null && string.Equals(_loadedPath, path, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _loadedPath = path;
        _notes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            if (File.Exists(path))
            {
                string json = File.ReadAllText(path);
                Dictionary<string, string> loaded = JsonConvert.DeserializeObject<Dictionary<string, string>>(json);
                if (loaded != null)
                {
                    foreach ((string key, string value) in loaded)
                    {
                        if (!string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(value))
                        {
                            _notes[key.Trim()] = value;
                        }
                    }
                }
            }
        }
        catch
        {
            // Keep an empty dictionary if the file is unreadable or corrupt.
        }
    }

    private static void SaveLocked()
    {
        string path = StorageFilePath;
        try
        {
            string directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string json = JsonConvert.SerializeObject(_notes, Formatting.Indented);
            string tempPath = path + ".tmp";
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, path, overwrite: true);
        }
        catch
        {
            // Ignore transient IO failures so closing a popup never crashes the editor.
        }
    }
}
