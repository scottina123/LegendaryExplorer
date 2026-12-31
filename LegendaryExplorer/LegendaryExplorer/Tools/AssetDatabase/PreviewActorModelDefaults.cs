using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Controls;
using LegendaryExplorer.Dialogs;
using LegendaryExplorerCore.Packages;

namespace LegendaryExplorer.Tools.AssetDatabase;

public enum PreviewActorModelComponent
{
    Body,
    Head,
    Hair
}

public static class PreviewActorModelDefaults
{
    public const string NoneMeshName = "None";
    public const string BodyMeshName = "HMF_ARM_MIRa_MDL";
    public const string HeadMeshName = "HMF_HED_PROMiranda_MDL";
    public const string HairMeshName = "HMF_HIR_PROMiranda_MDL";

    public static string GetMeshName(PreviewActorModelComponent component) => component switch
    {
        PreviewActorModelComponent.Body => BodyMeshName,
        PreviewActorModelComponent.Head => HeadMeshName,
        PreviewActorModelComponent.Hair => HairMeshName,
        _ => throw new ArgumentOutOfRangeException(nameof(component))
    };

    public static bool IsNone(MeshRecord mesh) =>
        string.Equals(mesh?.MeshName, NoneMeshName, StringComparison.Ordinal);

    public static IReadOnlyList<MeshRecord> GetPickerMeshes(IEnumerable<MeshRecord> meshes,
        PreviewActorModelComponent component)
    {
        List<MeshRecord> pickerMeshes = meshes.ToList();
        if (component is not PreviewActorModelComponent.Body)
        {
            pickerMeshes.RemoveAll(IsNone);
            pickerMeshes.Insert(0, new MeshRecord(NoneMeshName, false, false, 0));
        }
        return pickerMeshes;
    }

    public static MeshRecord SelectMesh(Control owner, IEnumerable<MeshRecord> meshes,
        PreviewActorModelComponent component, string currentMeshName,
        Func<string, StringSelectorMeshSource> meshPreviewResolver = null)
    {
        IReadOnlyList<MeshRecord> pickerMeshes = GetPickerMeshes(meshes, component);
        string selectedName = StringSelectorDialog.GetValue(owner,
            $"Select the preview actor {component.ToString().ToLowerInvariant()} model.",
            $"Select {component} Model",
            pickerMeshes.Select(mesh => mesh.MeshName),
            string.IsNullOrEmpty(currentMeshName) && component is not PreviewActorModelComponent.Body
                ? NoneMeshName
                : currentMeshName,
            meshPreviewResolver: meshPreviewResolver);
        return string.IsNullOrEmpty(selectedName)
            ? null
            : pickerMeshes.FirstOrDefault(mesh => string.Equals(mesh.MeshName, selectedName,
                StringComparison.OrdinalIgnoreCase));
    }

    public static Func<string, StringSelectorMeshSource> CreateMeshPreviewResolver(
        IEnumerable<MeshRecord> meshes, AssetDB database, Func<int, string> getFilePath)
    {
        if (meshes == null || database == null || getFilePath == null)
        {
            return null;
        }

        var meshLookup = new Dictionary<string, MeshRecord>(StringComparer.OrdinalIgnoreCase);
        foreach (MeshRecord mesh in meshes)
        {
            if (mesh != null && !IsNone(mesh))
            {
                meshLookup.TryAdd(mesh.MeshName, mesh);
            }
        }

        return selectedName =>
        {
            if (string.IsNullOrEmpty(selectedName)
                || string.Equals(selectedName, NoneMeshName, StringComparison.OrdinalIgnoreCase)
                || !meshLookup.TryGetValue(selectedName, out MeshRecord mesh))
            {
                return null;
            }

            foreach (MeshUsage usage in GetUsages(mesh, database, baseGameOnly: false))
            {
                string filePath = getFilePath(usage.FileKey);
                if (!string.IsNullOrEmpty(filePath) && File.Exists(filePath))
                {
                    return new StringSelectorMeshSource(FilePath: filePath, UIndex: usage.UIndex);
                }
            }

            return null;
        };
    }

    public static MeshRecord FindDefaultMesh(IEnumerable<MeshRecord> meshes, AssetDB database,
        PreviewActorModelComponent component, MEGame game)
    {
        string preferredName = GetMeshName(component);
        string fallbackName = component is PreviewActorModelComponent.Body
            ? game switch
            {
                MEGame.LE1 or MEGame.ME1 => "QRN_FAC_ARM_LGTa_MDL",
                MEGame.LE2 or MEGame.ME2 => "QRN_TLI_LGTa_MDL",
                _ => "QRN_ARM_TLIa_MDL"
            }
            : null;

        MeshRecord preferredOfficialDlcMatch = null;
        MeshRecord preferredAnyMatch = null;
        MeshRecord fallbackMatch = null;
        foreach (MeshRecord candidate in meshes)
        {
            if (string.Equals(candidate.MeshName, preferredName, StringComparison.OrdinalIgnoreCase))
            {
                if (candidate.Usages.Any(usage => IsBaseGameUsage(database, usage)))
                {
                    return candidate;
                }

                if (preferredOfficialDlcMatch is null
                    && candidate.Usages.Any(usage => IsVanillaUsage(database, usage)))
                {
                    preferredOfficialDlcMatch = candidate;
                }
                else
                {
                    preferredAnyMatch ??= candidate;
                }
            }
            else if (fallbackName is not null && fallbackMatch is null
                && string.Equals(candidate.MeshName, fallbackName, StringComparison.OrdinalIgnoreCase))
            {
                fallbackMatch = candidate;
            }
        }

        return preferredOfficialDlcMatch ?? preferredAnyMatch ?? fallbackMatch;
    }

    public static IEnumerable<MeshUsage> GetUsages(MeshRecord mesh, AssetDB database, bool baseGameOnly)
    {
        return baseGameOnly
            ? mesh.Usages.Where(usage => IsBaseGameUsage(database, usage))
            : mesh.Usages
                .OrderByDescending(usage => IsBaseGameUsage(database, usage))
                .ThenByDescending(usage => IsVanillaUsage(database, usage));
    }

    public static bool IsVanillaUsage(AssetDB database, MeshUsage usage)
    {
        if (usage.IsInMod || usage.FileKey < 0 || usage.FileKey >= database.FileList.Count)
        {
            return false;
        }

        int directoryKey = database.FileList[usage.FileKey].DirectoryKey;
        if (directoryKey < 0 || directoryKey >= database.ContentDir.Count)
        {
            return false;
        }

        string contentDirectory = database.ContentDir[directoryKey];
        return !string.IsNullOrEmpty(contentDirectory)
               && !string.Equals(contentDirectory, "Unknown", StringComparison.OrdinalIgnoreCase)
               && !contentDirectory.Contains("DLC_MOD_", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsBaseGameUsage(AssetDB database, MeshUsage usage)
    {
        if (!IsVanillaUsage(database, usage))
        {
            return false;
        }

        int directoryKey = database.FileList[usage.FileKey].DirectoryKey;
        string contentDirectory = database.ContentDir[directoryKey];
        return !contentDirectory.Contains("DLC", StringComparison.OrdinalIgnoreCase);
    }
}
