using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorer.Tools.PackageEditor;
using LegendaryExplorerCore.Packages;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace LegendaryExplorer.UserControls.ExportLoaderControls;

internal sealed record BioMorphReferenceFace(
    string SourceName,
    string BaseHeadName,
    IReadOnlyDictionary<string, float> Features,
    IReadOnlyDictionary<string, float> ScalarOverrides,
    IReadOnlyDictionary<string, BioMorphReferenceColor> ColorOverrides);

internal readonly record struct BioMorphReferenceColor(float R, float G, float B, float A);

internal sealed record BioMorphReferenceCatalog(
    BioMorphSpecies Species,
    IReadOnlyList<BioMorphReferenceFace> Faces,
    string Error = null);

/// <summary>
/// Reads species-specific BioMorphFace populations already extracted by Asset Database generation.
/// No game packages are opened from the Morph Editor.
/// </summary>
internal static class BioMorphRandomizationCatalog
{
    private static readonly ConcurrentDictionary<string, Task<AssetDB>> DatabaseTasks = new(StringComparer.OrdinalIgnoreCase);

    public static async Task<BioMorphReferenceCatalog> GetCatalogAsync(MEGame game, BioMorphSpecies species)
    {
        if (!game.IsMEGame())
        {
            return new BioMorphReferenceCatalog(species, [], "Morph randomization is only available for Mass Effect games.");
        }

        if (species == BioMorphSpecies.Vorcha && game.IsLEGame()) return VorchaMorph.GetCatalog(game);

        string databasePath = AssetDatabaseWindow.GetDBPath(game);
        if (species == BioMorphSpecies.Unknown)
        {
            return new BioMorphReferenceCatalog(species, [], "The species could not be identified from m_oBaseHead.");
        }
        if (!File.Exists(databasePath))
        {
            return new BioMorphReferenceCatalog(species, [],
                $"The {game} Asset Database is not installed. Generate it from Tools > Asset Database, then try again.");
        }

        long databaseStamp = File.GetLastWriteTimeUtc(databasePath).Ticks;
        string gamePrefix = $"{game}|";
        string cacheKey = $"{gamePrefix}{databasePath}|{databaseStamp}";
        foreach (string staleKey in DatabaseTasks.Keys.Where(key =>
                     key.StartsWith(gamePrefix, StringComparison.OrdinalIgnoreCase)
                     && !key.Equals(cacheKey, StringComparison.OrdinalIgnoreCase)).ToArray())
        {
            DatabaseTasks.TryRemove(staleKey, out _);
        }
        Task<AssetDB> databaseTask = DatabaseTasks.GetOrAdd(cacheKey, _ => LoadDatabaseAsync(databasePath, game));
        AssetDB database;
        try
        {
            database = await databaseTask;
        }
        catch
        {
            DatabaseTasks.TryRemove(new KeyValuePair<string, Task<AssetDB>>(cacheKey, databaseTask));
            throw;
        }
        if (!string.Equals(database.DatabaseVersion, AssetDatabaseWindow.dbCurrentBuild, StringComparison.Ordinal))
        {
            return new BioMorphReferenceCatalog(species, [],
                $"The {game} Asset Database is version {database.DatabaseVersion ?? "unknown"}; version {AssetDatabaseWindow.dbCurrentBuild} is required. Rebuild the database, then try again.");
        }
        if (database.MorphFaces.Count == 0)
        {
            return new BioMorphReferenceCatalog(species, [],
                $"The {game} Asset Database contains no morph profiles. Rebuild it, then try again.");
        }

        // The female head uses the same material and feature names as the stock turian profiles.
        var referenceSpecies = species == BioMorphSpecies.TurianFemale ? BioMorphSpecies.Turian : species;
        List<BioMorphReferenceFace> faces = database.MorphFaces
            .Where(face => face.Species == referenceSpecies
                           && (referenceSpecies != BioMorphSpecies.Turian || face.BaseHeadName.GetBioMorphSpecies() == referenceSpecies)
                           && !face.IsMod
                           && (face.Features is { Length: > 0 }
                               || face.ScalarOverrides is { Length: > 0 }
                               || face.ColorOverrides is { Length: > 0 }))
            .Select(face => new BioMorphReferenceFace(
                GetSourceName(database, face),
                face.BaseHeadName,
                BuildFeatureDictionary(face.Features),
                BuildScalarDictionary(face.ScalarOverrides),
                BuildColorDictionary(face.ColorOverrides)))
            .Where(face => (face.Features.Count > 0 || face.ScalarOverrides.Count > 0 || face.ColorOverrides.Count > 0)
                           && face.Features.Values.All(value => float.IsFinite(value) && Math.Abs(value) <= 2f)
                           && face.ScalarOverrides.Values.All(float.IsFinite)
                           && face.ColorOverrides.Values.All(color => float.IsFinite(color.R)
                                                                      && float.IsFinite(color.G)
                                                                      && float.IsFinite(color.B)
                                                                      && float.IsFinite(color.A)))
            .ToList();

        return faces.Count > 0
            ? new BioMorphReferenceCatalog(species, faces)
            : new BioMorphReferenceCatalog(species, [],
                $"The {game} Asset Database contains no official {species.ToDisplayName()} morph profiles.");
    }

    private static Dictionary<string, float> BuildFeatureDictionary(BioMorphFeatureRecord[] features)
    {
        var result = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        if (features is null) return result;
        foreach (BioMorphFeatureRecord feature in features)
        {
            if (string.IsNullOrWhiteSpace(feature.Name)) continue;
            result[feature.Name] = result.GetValueOrDefault(feature.Name) + feature.Value;
        }
        return result;
    }

    private static Dictionary<string, float> BuildScalarDictionary(BioMorphScalarRecord[] scalars)
    {
        var result = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        if (scalars is null) return result;
        foreach (BioMorphScalarRecord scalar in scalars)
        {
            if (string.IsNullOrWhiteSpace(scalar.Name)) continue;
            result[scalar.Name] = scalar.Value;
        }
        return result;
    }

    private static Dictionary<string, BioMorphReferenceColor> BuildColorDictionary(BioMorphColorRecord[] colors)
    {
        var result = new Dictionary<string, BioMorphReferenceColor>(StringComparer.OrdinalIgnoreCase);
        if (colors is null) return result;
        foreach (BioMorphColorRecord color in colors)
        {
            if (string.IsNullOrWhiteSpace(color.Name)) continue;
            result[color.Name] = new BioMorphReferenceColor(color.R, color.G, color.B, color.A);
        }
        return result;
    }

    private static async Task<AssetDB> LoadDatabaseAsync(string databasePath, MEGame game)
    {
        var database = new AssetDB();
        await AssetDatabaseWindow.LoadDatabase(databasePath, game, database, CancellationToken.None);
        return database;
    }

    private static string GetSourceName(AssetDB database, BioMorphFaceRecord face)
    {
        string fileName = face.FileKey >= 0 && face.FileKey < database.FileList.Count
            ? database.FileList[face.FileKey].FileName
            : "Unknown package";
        return $"{fileName}: {face.MorphName}";
    }
}
