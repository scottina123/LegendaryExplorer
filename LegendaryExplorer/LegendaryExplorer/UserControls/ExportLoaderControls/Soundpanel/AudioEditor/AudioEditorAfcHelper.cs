using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;

namespace LegendaryExplorer.UserControls.ExportLoaderControls.Soundpanel.AudioEditor;

public enum AfcNameStatus
{
    NewAfc,
    ExistingLocalAfc,
    ExistingGameAfc,
    Invalid
}

public readonly record struct AfcNameValidationResult(
    string CleanName,
    AfcNameStatus Status,
    string StatusMessage,
    string ResolvedTargetPath)
{
    public bool IsValid => Status != AfcNameStatus.Invalid;
    public bool IsCollision => Status is AfcNameStatus.ExistingLocalAfc or AfcNameStatus.ExistingGameAfc;
}

/// <summary>
/// Generates guaranteed non-colliding AFC names and validates user-provided custom AFC names
/// against local files, cooked directories, loaded game/DLC AFCs, and package WwiseStream references.
/// </summary>
public static class AudioEditorAfcHelper
{
    public static HashSet<string> CollectExistingAfcNames(
        IMEPackage package,
        IEnumerable<string> additionalKnownAfcs = null,
        bool includeGameFiles = true)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (additionalKnownAfcs != null)
        {
            foreach (string raw in additionalKnownAfcs)
            {
                string stripped = StripAfcExtension(raw);
                if (!string.IsNullOrWhiteSpace(stripped))
                    names.Add(stripped);
            }
        }

        if (package == null) return names;

        // 1. All AFCs referenced by WwiseStream exports in the current package
        foreach (var exp in package.Exports)
        {
            if (exp.ClassName != "WwiseStream" || exp.IsDefaultObject) continue;
            try
            {
                string referenced = exp.GetProperty<NameProperty>("Filename")?.Value.Instanced;
                if (!string.IsNullOrWhiteSpace(referenced))
                    names.Add(StripAfcExtension(referenced));
            }
            catch
            {
                // Best-effort scan of package exports
            }
        }

        // 2. All .afc files beside the package and in its top-level CookedPCConsole / CookedPC folder
        if (!string.IsNullOrWhiteSpace(package.FilePath))
        {
            AddAfcFilesInDirectory(Path.GetDirectoryName(package.FilePath), names);

            string cookedFolder = GetTopLevelCookedDirectory(package.FilePath, package.Game);
            if (!string.IsNullOrWhiteSpace(cookedFolder))
                AddAfcFilesInDirectory(cookedFolder, names);
        }

        // 3. All .afc files loaded in the game (basegame + all DLCs + installed mods)
        if (includeGameFiles && package.Game is MEGame.ME2 or MEGame.ME3 or MEGame.LE2 or MEGame.LE3)
        {
            try
            {
                var loaded = MELoadedFiles.GetFilesLoadedInGame(package.Game, includeAFCs: true);
                foreach (string key in loaded.Keys)
                {
                    if (key.EndsWith(".afc", StringComparison.OrdinalIgnoreCase))
                    {
                        names.Add(Path.GetFileNameWithoutExtension(key));
                    }
                }
            }
            catch
            {
                // Game path may not be configured in all environments or tests
            }
        }

        return names;
    }

    /// <summary>
    /// Generates a fresh AFC base name (without .afc extension) that does not collide with
    /// any local, cooked, game-loaded, or package-referenced AFC.
    /// </summary>
    public static string GenerateUniqueAfcName(
        IMEPackage package,
        string preferredBaseName = null,
        IEnumerable<string> additionalKnownAfcs = null,
        bool includeGameFiles = true)
    {
        var existing = CollectExistingAfcNames(package, additionalKnownAfcs, includeGameFiles);

        string stem = SanitizeStem(preferredBaseName);
        if (string.IsNullOrEmpty(stem))
        {
            string pkgStem = !string.IsNullOrWhiteSpace(package?.FilePath)
                ? Path.GetFileNameWithoutExtension(package.FilePath)
                : null;
            stem = SanitizeStem(pkgStem);
        }
        if (string.IsNullOrEmpty(stem))
        {
            stem = "CustomAudio";
        }

        string baseCandidate = stem.EndsWith("_Edited", StringComparison.OrdinalIgnoreCase)
            ? stem
            : $"{stem}_Edited";

        if (!existing.Contains(baseCandidate))
            return baseCandidate;

        for (int suffix = 1; suffix < 100000; suffix++)
        {
            string candidate = $"{baseCandidate}_{suffix}";
            if (!existing.Contains(candidate))
                return candidate;
        }

        return $"{baseCandidate}_{Guid.NewGuid().ToString("N")[..8]}";
    }

    /// <summary>
    /// Validates a user-entered custom AFC name and checks whether it creates a new AFC
    /// or collides with an existing local/game AFC.
    /// </summary>
    public static AfcNameValidationResult ValidateCustomAfcName(
        string rawName,
        IMEPackage package,
        IEnumerable<string> additionalKnownAfcs = null,
        bool includeGameFiles = true)
    {
        string clean = StripAfcExtension(rawName);
        if (string.IsNullOrWhiteSpace(clean))
        {
            return new AfcNameValidationResult(
                string.Empty,
                AfcNameStatus.Invalid,
                "Enter an AFC name.",
                string.Empty);
        }

        if (!IsValidAfcBaseName(clean))
        {
            return new AfcNameValidationResult(
                clean,
                AfcNameStatus.Invalid,
                "Use only letters, numbers, underscores, or hyphens.",
                string.Empty);
        }

        string packageDir = !string.IsNullOrWhiteSpace(package?.FilePath)
            ? Path.GetDirectoryName(package.FilePath)
            : string.Empty;
        string targetPath = !string.IsNullOrWhiteSpace(packageDir)
            ? Path.Combine(packageDir, clean + ".afc")
            : clean + ".afc";

        bool existsLocally = !string.IsNullOrWhiteSpace(packageDir) && File.Exists(targetPath);
        if (existsLocally)
        {
            return new AfcNameValidationResult(
                clean,
                AfcNameStatus.ExistingLocalAfc,
                "Exists locally (will append)",
                targetPath);
        }

        var existing = CollectExistingAfcNames(package, additionalKnownAfcs, includeGameFiles);
        if (existing.Contains(clean))
        {
            return new AfcNameValidationResult(
                clean,
                AfcNameStatus.ExistingGameAfc,
                "Matches existing game AFC!",
                targetPath);
        }

        return new AfcNameValidationResult(
            clean,
            AfcNameStatus.NewAfc,
            "New AFC",
            targetPath);
    }

    public static string StripAfcExtension(string rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName)) return string.Empty;
        string trimmed = rawName.Trim();
        if (trimmed.EndsWith(".afc", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[..^4].Trim();
        return trimmed;
    }

    public static bool IsValidAfcBaseName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        if (name.Length > 120) return false;
        if (Path.GetFileName(name) != name) return false;
        foreach (char c in name)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c == '_' || c == '-'))
                return false;
        }
        return true;
    }

    private static string SanitizeStem(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;
        string stripped = StripAfcExtension(input);
        var sb = new StringBuilder(stripped.Length);
        bool lastUnderscore = false;
        foreach (char c in stripped)
        {
            if (char.IsAsciiLetterOrDigit(c) || c == '-')
            {
                sb.Append(c);
                lastUnderscore = false;
            }
            else if (!lastUnderscore)
            {
                sb.Append('_');
                lastUnderscore = true;
            }
        }
        return sb.ToString().Trim('_', '-');
    }

    private static void AddAfcFilesInDirectory(string directory, HashSet<string> names)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return;
        try
        {
            foreach (string file in Directory.EnumerateFiles(directory, "*.afc", SearchOption.TopDirectoryOnly))
            {
                names.Add(Path.GetFileNameWithoutExtension(file));
            }
        }
        catch
        {
            // Ignore unreadable directories
        }
    }

    private static string GetTopLevelCookedDirectory(string packagePath, MEGame game)
    {
        string cooked = game == MEGame.ME2 ? "CookedPC" : "CookedPCConsole";
        int idx = packagePath.IndexOf(cooked, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return null;
        return Path.Combine(packagePath[..idx], cooked);
    }
}
