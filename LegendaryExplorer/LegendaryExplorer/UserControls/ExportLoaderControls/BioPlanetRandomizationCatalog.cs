using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorerCore.Packages;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace LegendaryExplorer.UserControls.ExportLoaderControls;

internal readonly record struct BioPlanetReferenceVector(float R, float G, float B, float A);

internal sealed record BioPlanetReferenceProfile(
    string SourceName,
    BioPlanetMaterialLayer Layer,
    IReadOnlyDictionary<string, float> Scalars,
    IReadOnlyDictionary<string, BioPlanetReferenceVector> Vectors);

internal sealed record BioPlanetReferenceCatalog(
    IReadOnlyList<BioPlanetReferenceProfile> Profiles,
    string Error = null);

/// <summary>
/// Reads official BioPlanet MIC populations extracted during Asset Database generation. No game
/// packages are opened from the Galaxy Map material editor.
/// </summary>
internal static class BioPlanetRandomizationCatalog
{
    private static readonly ConcurrentDictionary<string, Task<BioPlanetReferenceCatalog>> CatalogTasks = new(StringComparer.OrdinalIgnoreCase);

    public static async Task<BioPlanetReferenceCatalog> GetCatalogAsync(MEGame game)
    {
        if (game != MEGame.LE3)
        {
            return new BioPlanetReferenceCatalog([], "Galaxy Map material randomization requires an LE3 Asset Database.");
        }

        string databasePath = AssetDatabaseWindow.GetDBPath(game);
        if (!File.Exists(databasePath))
        {
            return new BioPlanetReferenceCatalog([], "The LE3 Asset Database is not installed. Generate it from Tools > Asset Database, then try again.");
        }

        long databaseStamp = File.GetLastWriteTimeUtc(databasePath).Ticks;
        string gamePrefix = $"{game}|";
        string cacheKey = $"{gamePrefix}{databasePath}|{databaseStamp}";

        foreach (string existingKey in CatalogTasks.Keys)
        {
            if (existingKey.StartsWith(gamePrefix, StringComparison.OrdinalIgnoreCase)
                && !existingKey.Equals(cacheKey, StringComparison.OrdinalIgnoreCase))
            {
                CatalogTasks.TryRemove(existingKey, out _);
            }
        }

        Task<BioPlanetReferenceCatalog> loadTask = CatalogTasks.GetOrAdd(cacheKey, _ => LoadCatalogAsync(databasePath, game));
        try
        {
            return await loadTask;
        }
        catch
        {
            CatalogTasks.TryRemove(new KeyValuePair<string, Task<BioPlanetReferenceCatalog>>(cacheKey, loadTask));
            throw;
        }
    }

    private static async Task<BioPlanetReferenceCatalog> LoadCatalogAsync(string databasePath, MEGame game)
    {
        var database = new AssetDB();
        await AssetDatabaseWindow.LoadDatabase(databasePath, game, database, CancellationToken.None);
        return BuildCatalog(database);
    }

    internal static BioPlanetReferenceCatalog BuildCatalog(AssetDB database)
    {
        if (!string.Equals(database.DatabaseVersion, AssetDatabaseWindow.dbCurrentBuild, StringComparison.Ordinal))
        {
            return new BioPlanetReferenceCatalog([],
                $"The LE3 Asset Database is version {database.DatabaseVersion ?? "unknown"}; version {AssetDatabaseWindow.dbCurrentBuild} is required. Rebuild it, then try again.");
        }
        if (database.BioPlanetMaterials.Count == 0)
        {
            return new BioPlanetReferenceCatalog([], "The LE3 Asset Database contains no BioPlanet material profiles. Rebuild it, then try again.");
        }

        List<BioPlanetReferenceProfile> profiles = [];
        foreach (BioPlanetMaterialProfileRecord profile in database.BioPlanetMaterials)
        {
            if (profile.IsMod || (profile.Scalars is not { Length: > 0 } && profile.Vectors is not { Length: > 0 }))
            {
                continue;
            }

            Dictionary<string, float> scalars = new(StringComparer.OrdinalIgnoreCase);
            bool allFinite = true;
            if (profile.Scalars is not null)
            {
                foreach (BioPlanetScalarParameterRecord scalar in profile.Scalars)
                {
                    if (!float.IsFinite(scalar.Value))
                    {
                        allFinite = false;
                        break;
                    }
                    if (!string.IsNullOrEmpty(scalar.Name))
                    {
                        scalars[scalar.Name] = scalar.Value;
                    }
                }
            }
            if (!allFinite)
            {
                continue;
            }

            Dictionary<string, BioPlanetReferenceVector> vectors = new(StringComparer.OrdinalIgnoreCase);
            if (profile.Vectors is not null)
            {
                foreach (BioPlanetVectorParameterRecord vector in profile.Vectors)
                {
                    if (!float.IsFinite(vector.R) || !float.IsFinite(vector.G)
                        || !float.IsFinite(vector.B) || !float.IsFinite(vector.A))
                    {
                        allFinite = false;
                        break;
                    }
                    if (!string.IsNullOrEmpty(vector.Name))
                    {
                        vectors[vector.Name] = new BioPlanetReferenceVector(vector.R, vector.G, vector.B, vector.A);
                    }
                }
            }
            if (!allFinite || (scalars.Count == 0 && vectors.Count == 0))
            {
                continue;
            }

            profiles.Add(new BioPlanetReferenceProfile(
                GetSourceName(database, profile),
                profile.Layer,
                scalars,
                vectors));
        }

        return profiles.Count > 0
            ? new BioPlanetReferenceCatalog(profiles)
            : new BioPlanetReferenceCatalog([], "The LE3 Asset Database contains no official BioPlanet material profiles.");
    }

    private static string GetSourceName(AssetDB database, BioPlanetMaterialProfileRecord profile)
    {
        string fileName = profile.FileKey >= 0 && profile.FileKey < database.FileList.Count
            ? database.FileList[profile.FileKey].FileName
            : "Unknown package";
        return $"{fileName}: {profile.PlanetName} ({profile.MaterialName})";
    }
}
