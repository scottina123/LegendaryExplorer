using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.Classes;

namespace LegendaryExplorerCore.Textures
{
    /// <summary>Relocates cooked mip payloads without decoding pixels or rebuilding mipmaps.</summary>
    public static class TextureCacheMover
    {
        public static bool IsBakedLighting(ExportEntry export) =>
            export.ClassName is "LightMapTexture2D" or "ShadowMapTexture2D";

        /// <summary>TextureCube faces must stay package-stored; UE3 does not stream cubemap faces from a TFC.</summary>
        public static bool IsCubemapFace(ExportEntry export) =>
            export.Parent?.ClassName == "TextureCube";

        /// <summary>
        /// Direct shadow-factor maps (<c>ShadowMap2D.bIsShadowFactorTexture = true</c>, the default in UE3 and used by all LE2
        /// shadow maps) must stay package-stored with <c>NeverStream = true</c>; vanilla LE3 stores 0 of 22,388 shadow-factor maps
        /// in a TFC and only streams signed-distance-field (<c>bIsShadowFactorTexture = false</c>) shadow maps.
        /// </summary>
        public static bool IsShadowFactorMap(ExportEntry export)
        {
            if (export.ClassName != "ShadowMapTexture2D" || export.FileRef == null)
                return false;
            foreach (var candidate in export.FileRef.Exports)
            {
                if (candidate.IsTrash() || candidate.IsDefaultObject || candidate.ClassName != "ShadowMap2D")
                    continue;
                var props = candidate.GetProperties();
                if (props.GetProp<ObjectProperty>("Texture")?.Value != export.UIndex)
                    continue;
                if (props.GetProp<BoolProperty>("bIsShadowFactorTexture")?.Value != false)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Appends to the destination cache, preserving its GUID and existing offsets.
        /// Keeps the six smallest resident mips for ordinary texture streaming. Baked lighting
        /// also permits moving its top mip when there are six or fewer mips (including single-mip
        /// shadow maps). NeverStream is cleared whenever mips are moved to a cache, because UE3
        /// refuses to stream external TFC mips while NeverStream is set. TextureCube faces and
        /// direct shadow-factor maps (<see cref="IsShadowFactorMap"/>) are never moved.
        /// Lighting already using an external cache retains its existing resident/external split.
        /// For LE games, raw (uncompressed) payloads are Oodle-compressed as they move, the way LE caches store them.
        /// Returns the number of relocated mips; zero leaves the export and cache unchanged.
        /// </summary>
        /// <param name="writtenPayloads">Optional, for moving many textures into one cache: the mip payloads already in it, by
        /// <see cref="PayloadKey"/>, to their offsets. An identical payload points at the existing copy instead of being written
        /// again; new payloads are added. Use one dictionary per cache, filled only by this method.</param>
        public static int MoveToCache(ExportEntry export, string targetPath, IDictionary<string, int> writtenPayloads = null)
            => MoveToCache(export, targetPath, writtenPayloads, null);

        /// <summary>Append to a caller-owned cache with a GUID header, keeping the write lock across a batch.</summary>
        public static int MoveToOpenCache(ExportEntry export, FileStream cache, IDictionary<string, int> writtenPayloads = null)
            => MoveToCache(export, cache.Name, writtenPayloads, cache);

        private static int MoveToCache(ExportEntry export, string targetPath, IDictionary<string, int> writtenPayloads, FileStream cache)
        {
            if (!export.IsTexture() || export.Game <= MEGame.ME1)
                throw new ArgumentException("A ME2/ME3/LE texture is required.", nameof(export));
            if (IsCubemapFace(export) || IsShadowFactorMap(export))
                return 0;

            var binary = (UTexture2D)ObjectBinary.From(export);
            var props = export.GetProperties();
            string sourceCache = props.GetProp<NameProperty>("TextureFileCacheName")?.Value.Name;
            bool lighting = IsBakedLighting(export);
            bool externalLighting = lighting && binary.Mips.Any(m => m.StorageType != StorageTypes.empty && !m.IsLocallyStored);
            int residentStart = Math.Max(0, binary.Mips.Count(m => m.StorageType != StorageTypes.empty) - 6);
            int populatedIndex = 0;
            var toMove = binary.Mips.Where(m =>
            {
                if (m.StorageType == StorageTypes.empty) return false;
                bool move = !m.IsLocallyStored || (!externalLighting
                    && (populatedIndex < residentStart || (lighting && populatedIndex == 0)));
                populatedIndex++;
                return move;
            }).ToList();
            if (toMove.Count == 0) return 0;

            // Read every source before opening the destination, including when both caches are the same.
            var payloads = toMove.Select(m => m.IsLocallyStored ? m.Mip : Texture2D.GetTextureData(export.Game, m.Mip,
                m.StorageType, false, m.UncompressedSize, m.CompressedSize, m.DataOffset,
                sourceCache, packagePathForLocalLookup: export.FileRef.FilePath)).ToList();
            if (payloads.Where((data, i) => data.Length != toMove[i].CompressedSize).Any())
                throw new InvalidDataException("Cooked mip payload size does not match its header.");
            // LE caches hold Oodle chunks (as the game's own and LEX's lightmap writer do); package-stored LE mips are raw because
            // the package itself is compressed, so compress them on the way out instead of filling the cache with raw data.
            if (export.Game.IsLEGame())
            {
                for (int i = 0; i < toMove.Count; i++)
                {
                    if (((int)toMove[i].StorageType & ~(int)StorageFlags.externalFile) != (int)StorageTypes.pccUnc) continue;
                    payloads[i] = TextureCompression.CompressTexture(payloads[i], StorageTypes.extOodle);
                    toMove[i].StorageType = StorageTypes.pccOodle;
                    toMove[i].CompressedSize = payloads[i].Length;
                }
            }

            bool existingCache = cache != null || File.Exists(targetPath);
            using var ownedStream = cache == null
                ? new FileStream(targetPath, existingCache ? FileMode.Open : FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read)
                : null;
            var stream = cache ?? ownedStream;
            if (!existingCache) stream.WriteGuid(Guid.NewGuid());
            if (stream.Length < 16) throw new InvalidDataException("The destination TFC has no valid GUID header.");
            stream.Position = 0;
            Guid cacheGuid = stream.ReadGuid();
            long originalLength = stream.Length;
            if (originalLength + payloads.Sum(data => (long)data.Length) > int.MaxValue)
                throw new IOException("The destination TFC would exceed the supported 2 GiB offset range.");

            byte[] originalExport = export.Data;
            var addedPayloads = new List<string>();
            try
            {
                stream.Position = originalLength;
                for (int i = 0; i < toMove.Count; i++)
                {
                    var mip = toMove[i];
                    string key = writtenPayloads != null ? PayloadKey(mip.StorageType, mip.UncompressedSize, payloads[i]) : null;
                    if (key != null && writtenPayloads.TryGetValue(key, out int existingOffset))
                    {
                        mip.DataOffset = existingOffset;
                    }
                    else
                    {
                        mip.DataOffset = checked((int)stream.Position);
                        stream.Write(payloads[i]);
                        if (key != null)
                        {
                            writtenPayloads[key] = mip.DataOffset;
                            addedPayloads.Add(key);
                        }
                    }
                    mip.StorageType |= (StorageTypes)StorageFlags.externalFile;
                    mip.Mip = [];
                }
                stream.Flush();
                if (binary.TextureGuid == Guid.Empty)
                    binary.TextureGuid = Guid.NewGuid();
                props.AddOrReplaceProp(new NameProperty(Path.GetFileNameWithoutExtension(targetPath), "TextureFileCacheName"));
                props.AddOrReplaceProp(cacheGuid.ToGuidStructProp("TFCFileGuid"));
                props.RemoveNamedProperty("NeverStream");
                if (export.ClassName == "ShadowMapTexture2D")
                    props.AddOrReplaceProp(new BoolProperty(false, "SRGB"));
                export.WritePropertiesAndBinary(props, binary);
            }
            catch
            {
                export.Data = originalExport;
                stream.SetLength(originalLength);
                foreach (string key in addedPayloads) writtenPayloads.Remove(key);
                throw;
            }
            return toMove.Count;
        }

        /// <summary>
        /// Adds the payloads that packages already use in an existing cache to a <see cref="MoveToCache"/> payload map, so moving
        /// textures into that cache again (re-porting the same files, for example) reuses those copies instead of appending new ones.
        /// Only mips whose texture names this cache and carries its GUID are read. Unreadable packages are skipped.
        /// Returns the number of payloads added.
        /// </summary>
        public static int AddPayloadsInUse(string cachePath, IEnumerable<string> packagePaths, IDictionary<string, int> writtenPayloads)
        {
            if (!File.Exists(cachePath)) return 0;
            string cacheName = Path.GetFileNameWithoutExtension(cachePath);
            using var cache = new FileStream(cachePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (cache.Length < 16) return 0;
            Guid cacheGuid = cache.ReadGuid();
            var readOffsets = new HashSet<int>();
            int added = 0;
            foreach (string packagePath in packagePaths)
            {
                IMEPackage package;
                try { package = MEPackageHandler.UnsafePartialLoad(packagePath, e => e.IsTexture()); }
                catch { continue; }
                using (package)
                {
                    if (package.Game <= MEGame.ME1) continue;
                    foreach (var export in package.Exports)
                    {
                        if (!export.IsTexture() || !export.IsDataLoaded()) continue;
                        var props = export.GetProperties();
                        if (!string.Equals(props.GetProp<NameProperty>("TextureFileCacheName")?.Value.Name, cacheName, StringComparison.OrdinalIgnoreCase))
                            continue;
                        var guidProp = props.GetProp<StructProperty>("TFCFileGuid");
                        if (guidProp != null && CommonStructs.GetGuid(guidProp) != cacheGuid) continue;
                        UTexture2D binary;
                        try { binary = (UTexture2D)ObjectBinary.From(export); }
                        catch { continue; }
                        foreach (var mip in binary.Mips)
                        {
                            if (mip.StorageType == StorageTypes.empty || mip.IsLocallyStored || mip.DataOffset < 16 || mip.CompressedSize <= 0
                                || (long)mip.DataOffset + mip.CompressedSize > cache.Length || !readOffsets.Add(mip.DataOffset))
                                continue;
                            cache.Position = mip.DataOffset;
                            byte[] payload = cache.ReadToBuffer(mip.CompressedSize);
                            if (writtenPayloads.TryAdd(PayloadKey(mip.StorageType, mip.UncompressedSize, payload), mip.DataOffset)) added++;
                        }
                    }
                }
            }
            return added;
        }

        /// <summary>Identifies a cooked mip payload: its compression, size and content.</summary>
        public static string PayloadKey(StorageTypes storageType, int uncompressedSize, byte[] payload) =>
            $"{(int)storageType & ~(int)StorageFlags.externalFile}:{uncompressedSize}:{Convert.ToHexString(SHA256.HashData(payload))}";
    }
}
