using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Textures;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace LegendaryExplorer.Tools.PackageEditor;

internal static class MorphTextureCache
{
    // Subfolder PCCs share the cache at the root of the DLC's CookedPCConsole directory.
    internal static string ResolvePath(IMEPackage destination)
    {
        if (!Path.IsPathFullyQualified(destination.FilePath ?? "")) return null;
        for (var cooked = Directory.GetParent(destination.FilePath); cooked != null; cooked = cooked.Parent)
        {
            if (!cooked.Name.Equals(MEDirectories.CookedName(destination.Game), StringComparison.OrdinalIgnoreCase)) continue;
            var dlc = cooked.Parent?.Name.NormalizeDLCFolderName();
            if (dlc?.StartsWith("DLC_MOD_", StringComparison.OrdinalIgnoreCase) != true) return null;

            string standard = Path.Combine(cooked.FullName, $"Textures_{dlc}.tfc");
            var caches = Directory.GetFiles(cooked.FullName, "*.tfc");
            if (caches.Length == 0) return standard;
            if (caches.Length == 1) return caches[0];
            if (File.Exists(standard)) return standard;
            throw new InvalidDataException($"Several texture caches exist in {cooked.FullName}. Cannot identify the cache for {dlc}.");
        }
        return null;
    }

    internal static ExportEntry Import(IMEPackage destination, IEnumerable<ExportEntry> textures, Func<ExportEntry> import)
    {
        // The relinker reuses existing assets by path. Only externalize new library textures.
        var pending = textures.Where(t => destination.FindEntry(t.InstancedFullPath) == null).ToArray();
        if (pending.Length == 0 || ResolvePath(destination) is not { } path) return import();

        var originalData = pending.ToDictionary(t => t, t => t.Data);
        bool exists = File.Exists(path);
        bool deleteOnFailure = false;
        try
        {
            using var stream = new FileStream(path, exists ? FileMode.Open : FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);
            if (!exists)
            {
                deleteOnFailure = true;
                stream.WriteGuid(Guid.NewGuid());
            }
            if (stream.Length < 16) throw new InvalidDataException($"{path} has no valid texture cache header.");
            stream.Position = 0;
            if (stream.ReadGuid() == Guid.Empty) throw new InvalidDataException($"{path} has an empty texture cache GUID.");

            // Hold one writer through the appends and relink. A failed import must not leave
            // an incomplete set of mips in the DLC cache or turn the private preview into a TFC user.
            long start = stream.Length;
            try
            {
                var payloads = new Dictionary<string, int>();
                foreach (var texture in pending)
                    TextureCacheMover.MoveToOpenCache(texture, stream, payloads);
                var result = import();
                deleteOnFailure = false;
                return result;
            }
            catch
            {
                if (exists && stream.Length != start) stream.SetLength(start);
                throw;
            }
        }
        finally
        {
            foreach (var (texture, data) in originalData) texture.Data = data;
            if (deleteOnFailure) File.Delete(path);
        }
    }
}
