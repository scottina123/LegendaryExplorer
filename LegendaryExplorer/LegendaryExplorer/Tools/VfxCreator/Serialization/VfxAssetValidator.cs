using System;
using System.Collections.Generic;
using System.Linq;
using LegendaryExplorer.Tools.VfxCreator.Meshes;
using LegendaryExplorer.Tools.VfxCreator.Models;
using LegendaryExplorerCore.Packages;

namespace LegendaryExplorer.Tools.VfxCreator.Serialization;

public sealed record VfxValidationIssue(bool IsError, string Message);

public sealed class VfxValidationResult
{
    public List<VfxValidationIssue> Issues { get; } = [];
    public bool IsValid => Issues.All(i => !i.IsError);
    public IEnumerable<string> Errors => Issues.Where(i => i.IsError).Select(i => i.Message);
    public IEnumerable<string> Warnings => Issues.Where(i => !i.IsError).Select(i => i.Message);
}

/// <summary>
/// Validates a <see cref="VfxProjectDocument"/> before committing generated ParticleSystem, Texture2D,
/// and Material exports into a package.
/// </summary>
public static class VfxAssetValidator
{
    public static VfxValidationResult Validate(VfxProjectDocument doc, IMEPackage package = null)
    {
        var result = new VfxValidationResult();
        if (doc is null)
        {
            result.Issues.Add(new(true, "No VFX document is loaded."));
            return result;
        }

        if (string.IsNullOrWhiteSpace(doc.Name))
        {
            result.Issues.Add(new(true, "ParticleSystem asset name cannot be empty."));
        }
        else if (doc.Name.Any(ch => char.IsWhiteSpace(ch) || ch == '.' || ch == '/' || ch == '\\'))
        {
            result.Issues.Add(new(true, $"ParticleSystem name '{doc.Name}' contains invalid characters (spaces, dots, or slashes)."));
        }

        if (doc.Emitters.Count == 0)
        {
            result.Issues.Add(new(true, "Add at least one particle emitter before creating the ParticleSystem."));
        }

        var caps = VfxGameCapabilities.ForGame(package?.Game ?? doc.TargetGame);
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < doc.Emitters.Count; i++)
        {
            VfxEmitterDocument emitter = doc.Emitters[i];
            if (string.IsNullOrWhiteSpace(emitter.Name))
            {
                result.Issues.Add(new(true, $"Emitter #{i + 1} has an empty name."));
            }
            else if (!seenNames.Add(emitter.Name))
            {
                result.Issues.Add(new(false, $"Duplicate emitter name '{emitter.Name}'. Consider giving each emitter a distinct name."));
            }

            if (emitter.Duration <= 0f)
            {
                result.Issues.Add(new(true, $"{emitter.Name}: Emitter duration must be greater than 0."));
            }

            // (one that's kept as it is sets the lifetime itself)
            bool keepsLifetime = emitter.PreservedModuleSummaries.Any(name => name == "ParticleModuleLifetime" || name.StartsWith("ParticleModuleUberLTI", StringComparison.Ordinal));
            if (!keepsLifetime && emitter.Lifetime.Evaluate(0f, 0f) <= 0f && emitter.Lifetime.Evaluate(0f, 1f) <= 0f)
            {
                result.Issues.Add(new(true, $"{emitter.Name}: Particle lifetime must be greater than 0."));
            }

            if (VfxMeshBuilder.NeedsNewMesh(emitter) && (package?.Game ?? doc.TargetGame) is MEGame.ME1 or MEGame.ME2 or MEGame.UDK)
            {
                result.Issues.Add(new(false, $"{emitter.Name}: Generated and reshaped meshes can only be saved for ME3 and Legendary Edition."));
            }

            if (emitter.RenderMode == VfxCreatorRenderMode.Mesh && !string.IsNullOrWhiteSpace(emitter.MeshAssetPath) && package is not null)
            {
                if (package.FindEntry(emitter.MeshAssetPath) is null)
                {
                    result.Issues.Add(new(false, $"{emitter.Name}: Mesh '{emitter.MeshAssetPath}' was not found in the target package."));
                }
            }

            if (emitter.Material.SourceKind == VfxMaterialSourceKind.ExistingPackageMaterial)
            {
                if (string.IsNullOrWhiteSpace(emitter.Material.ExistingMaterialPath))
                {
                    result.Issues.Add(new(false, $"{emitter.Name}: Existing material path is blank; a fallback particle material will be used."));
                }
                else if (package is not null && package.FindEntry(emitter.Material.ExistingMaterialPath) is null)
                {
                    result.Issues.Add(new(true, $"{emitter.Name}: Assigned material '{emitter.Material.ExistingMaterialPath}' does not exist in {package.FilePath ?? "the package"}."));
                }
            }

            if (emitter.Material.SourceKind == VfxMaterialSourceKind.MaterialInstance && !string.IsNullOrWhiteSpace(emitter.Material.ParentMaterialPath) && package is not null)
            {
                if (package.FindEntry(emitter.Material.ParentMaterialPath) is null)
                {
                    result.Issues.Add(new(true, $"{emitter.Name}: Parent material '{emitter.Material.ParentMaterialPath}' does not exist in the target package."));
                }
            }

            if (emitter.Material.DiffuseTextureId is { } texId && doc.FindTexture(texId) is null)
            {
                result.Issues.Add(new(false, $"{emitter.Name}: Referenced procedural texture ID was not found in project textures."));
            }

            if (!caps.IsRenderModeSupported(emitter.RenderMode, out string modeReason))
            {
                result.Issues.Add(new(false, $"{emitter.Name}: {modeReason}"));
            }
        }

        if (doc.UseFixedBounds)
        {
            if (doc.BoundsMinX >= doc.BoundsMaxX || doc.BoundsMinY >= doc.BoundsMaxY || doc.BoundsMinZ >= doc.BoundsMaxZ)
            {
                // (some of the game's own effects have this, and can be edited anyway)
                bool isNew = doc.Emitters.All(emitter => emitter.OriginalEmitterUIndex is null);
                result.Issues.Add(new(isNew, "Fixed bounding box minimum coordinates must be less than maximum coordinates."));
            }
        }

        return result;
    }
}
