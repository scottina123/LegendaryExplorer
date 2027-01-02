using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Media;
using LegendaryExplorer.Misc;
using LegendaryExplorer.Tools.VfxCreator.Models;
using LegendaryExplorer.Tools.VfxCreator.Textures;

namespace LegendaryExplorer.Tools.VfxCreator.Presets;

/// <summary>
/// Persists custom user VFX presets and reusable individual emitter presets under the fork's AppData folder,
/// plus supports importing/exporting standalone preset JSON files.
/// </summary>
public static class VfxUserPresetStore
{
    public static string EffectsDirectory => Path.Combine(AppDirectories.AppDataFolder, "VfxCreator", "Presets", "Effects");

    public static string EmittersDirectory => Path.Combine(AppDirectories.AppDataFolder, "VfxCreator", "Presets", "Emitters");

    public static string SaveCustomEffectPreset(VfxProjectDocument document, string presetName)
    {
        Directory.CreateDirectory(EffectsDirectory);
        string safeName = SanitizeFileName(string.IsNullOrWhiteSpace(presetName) ? document.Name : presetName);
        string path = Path.Combine(EffectsDirectory, $"{safeName}.lexvfx.json");
        var copy = document.Clone();
        copy.Name = presetName;
        copy.EditingParticleSystemUIndex = null;
        File.WriteAllText(path, copy.ToJson());
        return path;
    }

    public static List<VfxPresetDescriptor> LoadCustomEffectPresets()
    {
        var result = new List<VfxPresetDescriptor>();
        if (!Directory.Exists(EffectsDirectory))
        {
            return result;
        }

        foreach (string file in Directory.GetFiles(EffectsDirectory, "*.lexvfx.json").OrderBy(f => f))
        {
            try
            {
                string json = File.ReadAllText(file);
                VfxProjectDocument previewDoc = VfxProjectDocument.FromJson(json);
                string presetName = Path.GetFileName(file).Replace(".lexvfx.json", "", StringComparison.OrdinalIgnoreCase);
                Color accent = ExtractAccentColor(previewDoc);
                result.Add(new VfxPresetDescriptor(
                    $"custom:{presetName.ToLowerInvariant()}",
                    presetName,
                    "Custom",
                    $"Custom user preset ({previewDoc.Emitters.Count} emitter{(previewDoc.Emitters.Count == 1 ? "" : "s")}).",
                    accent,
                    Colors.White,
                    ProceduralGeneratorType.Sparks,
                    IsCustom: true,
                    CreateDocument: game =>
                    {
                        var loaded = VfxProjectDocument.FromJson(File.ReadAllText(file));
                        loaded.TargetGame = game;
                        loaded.EditingParticleSystemUIndex = null;
                        loaded.SourcePresetName = presetName;
                        return loaded;
                    },
                    FilePath: file));
            }
            catch
            {
                // Skip malformed preset files gracefully
            }
        }

        return result;
    }

    public static void DeleteCustomEffectPreset(string filePath)
    {
        if (!string.IsNullOrWhiteSpace(filePath) && File.Exists(filePath))
        {
            File.Delete(filePath);
        }
    }

    public static string SaveEmitterPreset(VfxEmitterDocument emitter, ProceduralTextureDocument diffuseTexture, string presetName)
    {
        Directory.CreateDirectory(EmittersDirectory);
        string safeName = SanitizeFileName(string.IsNullOrWhiteSpace(presetName) ? emitter.Name : presetName);
        string path = Path.Combine(EmittersDirectory, $"{safeName}.lexemitter.json");
        var bundle = new VfxEmitterPresetBundle(presetName, emitter.Clone(newId: true), diffuseTexture?.Clone(newId: true));
        if (bundle.Texture is not null)
        {
            bundle.Emitter.Material.DiffuseTextureId = bundle.Texture.Id;
        }
        File.WriteAllText(path, JsonSerializer.Serialize(bundle, VfxProjectDocument.JsonOptions));
        return path;
    }

    public static List<VfxEmitterPresetBundle> LoadEmitterPresets()
    {
        var result = new List<VfxEmitterPresetBundle>();
        if (!Directory.Exists(EmittersDirectory))
        {
            return result;
        }

        foreach (string file in Directory.GetFiles(EmittersDirectory, "*.lexemitter.json").OrderBy(f => f))
        {
            try
            {
                var bundle = JsonSerializer.Deserialize<VfxEmitterPresetBundle>(File.ReadAllText(file), VfxProjectDocument.JsonOptions);
                if (bundle?.Emitter is not null)
                {
                    result.Add(bundle);
                }
            }
            catch
            {
                // Skip malformed files
            }
        }

        return result;
    }

    public static VfxEmitterPresetBundle LoadEmitterPresetFromFile(string filePath)
        => JsonSerializer.Deserialize<VfxEmitterPresetBundle>(File.ReadAllText(filePath), VfxProjectDocument.JsonOptions)
           ?? throw new InvalidDataException("Invalid emitter preset file.");

    private static Color ExtractAccentColor(VfxProjectDocument doc)
    {
        var first = doc.Emitters.FirstOrDefault();
        if (first is null) return Color.FromRgb(120, 185, 255);
        var c = first.InitialColor.Evaluate(0.5f);
        return Color.FromRgb(
            (byte)Math.Clamp(c.X * 255f, 40f, 255f),
            (byte)Math.Clamp(c.Y * 255f, 40f, 255f),
            (byte)Math.Clamp(c.Z * 255f, 40f, 255f));
    }

    private static string SanitizeFileName(string name)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        string cleaned = new string(name.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray()).Trim();
        return string.IsNullOrEmpty(cleaned) ? "CustomPreset" : cleaned;
    }
}

public sealed record VfxEmitterPresetBundle(string Name, VfxEmitterDocument Emitter, ProceduralTextureDocument Texture);
