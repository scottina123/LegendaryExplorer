using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using LegendaryExplorer.Misc;
using LegendaryExplorer.Tools.MaterialEditor;
using LegendaryExplorer.Tools.MaterialShaderCompilation;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Shaders;
using LegendaryExplorerCore.Textures;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.ObjectInfo;
using Texture2D = LegendaryExplorerCore.Unreal.Classes.Texture2D;

namespace LegendaryExplorer.Tools.PackageEditor.Experiments
{
    /// <summary>
    /// Ports an LE2 level (its BioP, every BioA file it streams, and optionally its BioS/BioSnd sound files, never BioD) into new LE3 level packages.
    /// BioP/BioA strip Kismet; BioS/BioSnd keep their volumes and Kismet sequences, convert LE2 audio/banks/environments to LE3,
    /// and pack all ported external WwiseStreams into a single AFC file.
    /// </summary>
    public static class LE2LevelPorter
    {
        private const string LevelPath = "TheWorld.PersistentLevel";
        private const string MainSequencePath = "TheWorld.PersistentLevel.Main_Sequence";

        /// <summary>Classes LE2 has and LE3 doesn't.</summary>
        private static readonly Lazy<HashSet<string>> LE2OnlyClasses = new(() =>
            GlobalUnrealObjectInfo.GetClasses(MEGame.LE2).Keys.Except(GlobalUnrealObjectInfo.GetClasses(MEGame.LE3).Keys).ToHashSet());

        /// <summary>What the port does besides its fixed clean-up. Everything is off by default.</summary>
        /// <param name="UseHighestMountedFiles">Port the highest mounted LE2 version of the BioP, each BioA, and each BioS/BioSnd (DLC and patch overrides).</param>
        /// <param name="CreateAndShowWeapons">bCreateAndShowWeapons on the ported BioP's BioWorldInfo.</param>
        /// <param name="UseCasualAppearance">bUseCasualAppearance on the ported BioP's BioWorldInfo.</param>
        /// <param name="NewLevelName">Optional new level name replacing the BioP_/BioA_/BioS_/BioSnd_ prefix (e.g. "LE2CitHub" turns BioP_CitHub, BioA_CitHub_100, and BioS_CitHub into BioP_LE2CitHub, BioA_LE2CitHub_100, and BioS_LE2CitHub).</param>
        /// <param name="PortBioSnd">Also port the level's BioS/BioSnd sound sublevels (with volumes and Kismet sequences) and convert audio for LE3.</param>
        /// <param name="AfcName">Optional single AFC base name (without .afc) for ported WwiseStreams; when blank, an auto-incrementing sample name is used.</param>
        public sealed record PortOptions(bool UseHighestMountedFiles = false, bool CreateAndShowWeapons = false, bool UseCasualAppearance = false,
            string NewLevelName = null, bool PortBioSnd = false, string AfcName = null);

        /// <summary>Returns true if <paramref name="packageName"/> is an LE2 sound sublevel (<c>BioS_*</c> or <c>BioSnd_*</c>).</summary>
        public static bool IsSoundLevelPackage(string packageName) =>
            !string.IsNullOrWhiteSpace(packageName) &&
            (packageName.StartsWith("BioS_", StringComparison.OrdinalIgnoreCase) ||
             packageName.StartsWith("BioSnd_", StringComparison.OrdinalIgnoreCase));

        /// <summary>Returns the level base name with any leading BioP_/BioA_/BioSnd_/BioS_ prefix and .pcc extension removed.</summary>
        public static string ExtractLevelName(string packageOrFileName)
        {
            if (string.IsNullOrWhiteSpace(packageOrFileName)) return "";
            string name = packageOrFileName.Trim();
            if (name.EndsWith(".pcc", StringComparison.OrdinalIgnoreCase))
                name = name[..^4];
            if (name.StartsWith("BioSnd_", StringComparison.OrdinalIgnoreCase))
                name = name[7..];
            else if (name.StartsWith("BioP_", StringComparison.OrdinalIgnoreCase) ||
                     name.StartsWith("BioA_", StringComparison.OrdinalIgnoreCase) ||
                     name.StartsWith("BioS_", StringComparison.OrdinalIgnoreCase))
                name = name[5..];
            return name;
        }

        /// <summary>Normalizes a user-entered level name (stripping whitespace, optional .pcc, and optional BioP_/BioA_ prefix).</summary>
        public static string NormalizeLevelName(string newLevelName)
        {
            if (string.IsNullOrWhiteSpace(newLevelName)) return null;
            string normalized = ExtractLevelName(newLevelName);
            return string.IsNullOrWhiteSpace(normalized) ? null : normalized;
        }

        /// <summary>Validates a normalized or raw user-entered level name for UE3 package naming.</summary>
        public static bool IsValidLevelName(string newLevelName, out string error)
        {
            string normalized = NormalizeLevelName(newLevelName);
            if (string.IsNullOrEmpty(normalized))
            {
                error = "Enter a new level name (for example, LE2CitHub).";
                return false;
            }
            if (!char.IsAsciiLetterOrDigit(normalized[0]))
            {
                error = "The level name must start with a letter or digit.";
                return false;
            }
            foreach (char c in normalized)
            {
                if (!char.IsAsciiLetterOrDigit(c) && c != '_')
                {
                    error = $"'{c}' is not valid in a level package name. Use only letters, digits, and underscores.";
                    return false;
                }
            }
            error = null;
            return true;
        }

        /// <summary>
        /// Maps every source package name (without .pcc) to its output package name (without .pcc).
        /// When <paramref name="newLevelName"/> is null/empty or matches the BioP's existing level name, names are unchanged.
        /// Sublevels starting with <c>BioA_&lt;oldLevel&gt;</c>, <c>BioS_&lt;oldLevel&gt;</c>, or <c>BioSnd_&lt;oldLevel&gt;</c>
        /// (with or without an underscore separator, e.g. BioA_CitHub_100, BioA_OmgHub050_Normandy, BioS_OmgHub, BioSnd_EndGm1)
        /// have that prefix replaced with the new level name; sublevels using a different level prefix (e.g. BioA_Nor_100 or BioSnd_Nor
        /// streamed by BioP_EndGm1/BioP_EndGm3) receive <c>&lt;prefix&gt;&lt;newLevel&gt;_</c> before their original suffix
        /// so they cannot collide with LE3's own packages.
        /// </summary>
        public static Dictionary<string, string> BuildOutputNameMap(string sourceBioPName, IEnumerable<string> sourceSubLevelNames, string newLevelName)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string oldBase = ExtractLevelName(sourceBioPName);
            string newBase = NormalizeLevelName(newLevelName);
            bool renaming = newBase != null && !string.Equals(oldBase, newBase, StringComparison.Ordinal);

            string bioPOut = !renaming
                ? sourceBioPName
                : sourceBioPName.StartsWith("BioP_", StringComparison.OrdinalIgnoreCase)
                    ? $"BioP_{newBase}"
                    : newBase;
            map[sourceBioPName] = bioPOut;

            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { bioPOut };
            string[] subLevelPrefixes = ["BioA_", "BioSnd_", "BioS_"];
            foreach (string subLevel in sourceSubLevelNames.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (map.ContainsKey(subLevel)) continue;
                string mapped;
                if (!renaming)
                {
                    mapped = subLevel;
                }
                else
                {
                    mapped = null;
                    foreach (string prefix in subLevelPrefixes)
                    {
                        if (!subLevel.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                            continue;
                        string oldFullPrefix = prefix + oldBase;
                        mapped = oldBase.Length > 0 && subLevel.StartsWith(oldFullPrefix, StringComparison.OrdinalIgnoreCase)
                            ? $"{prefix}{newBase}{subLevel[oldFullPrefix.Length..]}"
                            : $"{prefix}{newBase}_{subLevel[prefix.Length..]}";
                        break;
                    }
                    mapped ??= $"{newBase}_{subLevel}";
                }

                string unique = mapped;
                for (int suffix = 2; !used.Add(unique); suffix++)
                    unique = $"{mapped}_{suffix}";
                map[subLevel] = unique;
            }
            return map;
        }

        /// <summary>The highest mounted LE2 version of <paramref name="path"/>'s file, or <paramref name="path"/> if LE2 doesn't load one.</summary>
        public static string HighestMounted(string path) =>
            MELoadedFiles.GetFilesLoadedInGame(MEGame.LE2).TryGetValue(Path.GetFileName(path), out string mounted) ? mounted : path;

        /// <summary>
        /// The BioA files <paramref name="bioPPath"/> streams or cooks with: by default resolved next to it first, then in the LE2 game; with
        /// <paramref name="highestMounted"/>, their highest mounted LE2 versions.
        /// </summary>
        public static List<string> FindBioAFiles(string bioPPath, bool highestMounted, out List<string> missing) =>
            FindStreamedFiles(bioPPath, n => n.StartsWith("BioA_", StringComparison.OrdinalIgnoreCase), highestMounted, out missing);

        /// <summary>
        /// The BioS / BioSnd sound files <paramref name="bioPPath"/> streams or cooks with: by default resolved next to it first, then in the LE2 game;
        /// with <paramref name="highestMounted"/>, their highest mounted LE2 versions.
        /// </summary>
        public static List<string> FindBioSndFiles(string bioPPath, bool highestMounted, out List<string> missing) =>
            FindStreamedFiles(bioPPath, n => IsSoundLevelPackage(n) && !n.Contains("_LOC_", StringComparison.OrdinalIgnoreCase), highestMounted, out missing);

        /// <summary>
        /// The BioD files <paramref name="bioPPath"/> streams or cooks with (used to scan for door actors to place in the main BioA).
        /// </summary>
        public static List<string> FindBioDFiles(string bioPPath, bool highestMounted, out List<string> missing) =>
            FindStreamedFiles(bioPPath, n => n.StartsWith("BioD_", StringComparison.OrdinalIgnoreCase) && !n.Contains("_LOC_", StringComparison.OrdinalIgnoreCase), highestMounted, out missing);

        /// <summary>
        /// Picks the main BioA package for <paramref name="bioPPath"/>: prefers the exact <c>BioA_&lt;levelName&gt;</c> match,
        /// falling back to the shortest <c>BioA_&lt;levelName&gt;*</c> match or the first BioA in <paramref name="bioAPaths"/>.
        /// </summary>
        public static string FindMainBioAPath(string bioPPath, IReadOnlyList<string> bioAPaths)
        {
            if (bioAPaths == null || bioAPaths.Count == 0)
                return null;
            string levelBase = ExtractLevelName(Path.GetFileNameWithoutExtension(bioPPath));
            if (!string.IsNullOrEmpty(levelBase))
            {
                string exactName = $"BioA_{levelBase}";
                string exact = bioAPaths.FirstOrDefault(p =>
                    string.Equals(Path.GetFileNameWithoutExtension(p), exactName, StringComparison.OrdinalIgnoreCase));
                if (exact != null)
                    return exact;

                string prefixed = bioAPaths
                    .Where(p => Path.GetFileNameWithoutExtension(p)?.StartsWith(exactName, StringComparison.OrdinalIgnoreCase) == true)
                    .OrderBy(p => Path.GetFileNameWithoutExtension(p)!.Length)
                    .FirstOrDefault();
                if (prefixed != null)
                    return prefixed;
            }
            return bioAPaths[0];
        }

        private static List<string> FindStreamedFiles(string bioPPath, Func<string, bool> nameFilter, bool highestMounted, out List<string> missing)
        {
            missing = [];
            using var bioP = MEPackageHandler.OpenMEPackage(bioPPath);
            if (bioP.Game != MEGame.LE2)
                throw new InvalidOperationException($"{Path.GetFileName(bioPPath)} is a {bioP.Game} package, not LE2.");

            var names = new List<string>(((MEPackage)bioP).AdditionalPackagesToCook);
            if (GetWorldInfo(bioP)?.GetProperty<ArrayProperty<ObjectProperty>>("StreamingLevels") is { } streaming)
                names.AddRange(streaming.Select(s => StreamedPackageName(bioP, s.Value)).Where(n => n != null));

            string folder = Path.GetDirectoryName(bioPPath);
            var gameFiles = MELoadedFiles.GetFilesLoadedInGame(MEGame.LE2);
            var files = new List<string>();
            foreach (string name in names.Where(nameFilter)
                         .Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string local = Path.Combine(folder, name + ".pcc");
                if (!highestMounted && File.Exists(local)) files.Add(local);
                else if (gameFiles.TryGetValue(name + ".pcc", out string inGame)) files.Add(inGame);
                else missing.Add(name);
            }
            return files;
        }

        /// <summary>
        /// Ports <paramref name="bioPPath"/>, <paramref name="bioAPaths"/>, and optional <paramref name="bioSndPaths"/> into
        /// <paramref name="outputFolder"/> as LE3 levels, overwriting files of the same name. Door actors (<c>SFXDoor</c>) from the
        /// level's <c>BioD_*</c> files are imported into the main <c>BioA</c>. Ported materials are recompiled for LE3.
        /// With <paramref name="tfcPath"/>, ported textures stored in the package move their large mips into that TFC; otherwise they stay
        /// in the packages. Ported BioS/BioSnd files keep their volumes and Kismet sequences, convert LE2 audio/banks/environments to LE3,
        /// and pack all ported external WwiseStreams into <paramref name="afcPath"/> (or an auto-incrementing sample AFC in
        /// <paramref name="outputFolder"/> when omitted). Returns the report, one line per item.
        /// </summary>
        public static List<string> Port(string bioPPath, IReadOnlyList<string> bioAPaths, string outputFolder, string tfcPath, PortOptions options,
            IProgress<string> progress, IReadOnlyList<string> bioSndPaths = null, string afcPath = null, IReadOnlyList<string> bioDPaths = null)
        {
            options ??= new PortOptions();
            if (!string.IsNullOrWhiteSpace(options.NewLevelName) && !IsValidLevelName(options.NewLevelName, out string nameError))
                throw new ArgumentException(nameError, nameof(options));
            if (!string.IsNullOrWhiteSpace(options.AfcName) && !LE2BioSndConverter.IsValidAfcName(options.AfcName, out string afcError))
                throw new ArgumentException(afcError, nameof(options));

            var report = new List<string>();
            bioSndPaths ??= [];
            string mainBioAPath = FindMainBioAPath(bioPPath, bioAPaths);
            if (bioDPaths == null && mainBioAPath != null)
            {
                try
                {
                    bioDPaths = FindBioDFiles(bioPPath, options.UseHighestMountedFiles, out _);
                }
                catch
                {
                    bioDPaths = [];
                }
            }
            bioDPaths ??= [];

            var files = new List<string> { bioPPath };
            files.AddRange(bioAPaths);
            files.AddRange(bioSndPaths);
            int soundStartIndex = 1 + bioAPaths.Count;
            var portedNames = files.Select(Path.GetFileNameWithoutExtension).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var outputNames = BuildOutputNameMap(
                Path.GetFileNameWithoutExtension(bioPPath),
                bioAPaths.Concat(bioSndPaths).Select(Path.GetFileNameWithoutExtension),
                options.NewLevelName);
            var renameMap = outputNames
                .Where(kv => !string.Equals(kv.Key, kv.Value, StringComparison.Ordinal))
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);

            // Resolve the single destination AFC path when sound sublevels are being ported.
            if (string.IsNullOrWhiteSpace(afcPath) && bioSndPaths.Count > 0)
            {
                string outputBioPName = outputNames[Path.GetFileNameWithoutExtension(bioPPath)];
                string resolvedAfc = LE2BioSndConverter.ResolveAfcName(
                    options.AfcName,
                    LE2BioSndConverter.DefaultSampleAfcBaseName(outputBioPName),
                    outputFolder,
                    out _);
                afcPath = Path.Combine(outputFolder, resolvedAfc + ".afc");
            }
            var afcPacker = !string.IsNullOrWhiteSpace(afcPath) ? new LE2BioSndConverter.SingleAfcPacker(afcPath) : null;

            // Find any ported sound levels not referenced by any BioTriggerStream in BioP or BioA so BioP can mark them always loaded/visible.
            var alwaysLoadSoundLevels = bioSndPaths.Count > 0
                ? FindUnreferencedSoundLevels(bioPPath, bioAPaths, bioSndPaths)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            ObjectInstanceDB donors = null;
            string donorPath = AppDirectories.GetObjectDatabasePath(MEGame.LE3);
            if (File.Exists(donorPath))
            {
                using var stream = File.OpenRead(donorPath);
                donors = ObjectInstanceDB.Deserialize(MEGame.LE3, stream);
            }
            else
            {
                report.Add($"No LE3 object database at {donorPath}, so nothing was replaced with LE3's own objects. Build it in the Asset Database to use donors.");
            }

            bool canRecompile = LE3MaterialRecompiler.CanRecompile(MEGame.LE3, out string noRecompileReason);
            if (!canRecompile)
                report.Add($"Materials were not recompiled: {noRecompileReason}");
            var recompiler = canRecompile ? new LE3MaterialRecompiler() : null;

            using var cache = new PackageCache();
            // Textures the files share go into the TFC once.
            var tfcPayloads = new Dictionary<string, int>();
            if (tfcPath != null && File.Exists(tfcPath))
            {
                // Re-porting into an existing TFC: reuse what packages around it (including earlier ports) already point at.
                string tfcName = Path.GetFileName(tfcPath);
                progress?.Report($"Reading textures already in {tfcName}");
                var users = Directory.EnumerateFiles(Path.GetDirectoryName(tfcPath)!, "*.pcc", SearchOption.AllDirectories)
                    .Concat(Directory.EnumerateFiles(outputFolder, "*.pcc"))
                    .Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase);
                int reused = TextureCacheMover.AddPayloadsInUse(tfcPath, users, tfcPayloads);
                if (reused > 0)
                    report.Add($"{tfcName} already exists: {reused} texture payloads in it are reused rather than written again.");
            }
            for (int i = 0; i < files.Count; i++)
            {
                bool isSoundLevel = i >= soundStartIndex;
                bool isMainBioA = mainBioAPath != null && string.Equals(files[i], mainBioAPath, StringComparison.OrdinalIgnoreCase);
                string sourceName = Path.GetFileNameWithoutExtension(files[i]);
                string outputName = outputNames[sourceName];
                string displayName = string.Equals(sourceName, outputName, StringComparison.Ordinal)
                    ? $"{sourceName}.pcc"
                    : $"{sourceName}.pcc -> {outputName}.pcc";
                progress?.Report($"Porting {displayName} ({i + 1} of {files.Count})");
                try
                {
                    PortFile(files[i], outputName, renameMap, i == 0 ? options : null, isSoundLevel,
                        i == 0 ? alwaysLoadSoundLevels : null, isMainBioA ? bioDPaths : null, outputFolder, tfcPath, tfcPayloads, afcPacker,
                        portedNames, donors, cache, recompiler, progress, report);
                }
                catch (Exception e)
                {
                    report.Add($"{displayName}: FAILED: {e.Message}");
                }
            }
            if (afcPacker != null && afcPacker.WrittenCount > 0)
            {
                report.Add($"Wrote {afcPacker.WrittenCount} audio stream{(afcPacker.WrittenCount == 1 ? "" : "s")} to {Path.GetFileName(afcPacker.AfcPath)}"
                           + (afcPacker.ExistingPayloadsReusedOnScan > 0 ? $" ({afcPacker.ExistingPayloadsReusedOnScan} existing payloads scanned for reuse)" : "") + ".");
            }
            return report;
        }

        private static HashSet<string> FindUnreferencedSoundLevels(string bioPPath, IReadOnlyList<string> bioAPaths, IReadOnlyList<string> bioSndPaths)
        {
            var soundNames = bioSndPaths.Select(Path.GetFileNameWithoutExtension).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in new[] { bioPPath }.Concat(bioAPaths))
            {
                try
                {
                    using var pkg = MEPackageHandler.OpenMEPackage(path);
                    foreach (var bts in pkg.Exports.Where(e => !e.IsDefaultObject && e.ClassName == "BioTriggerStream"))
                    {
                        if (bts.GetProperty<ArrayProperty<StructProperty>>("StreamingStates") is not { } states) continue;
                        foreach (var state in states)
                        {
                            foreach (string arrName in new[] { "VisibleChunkNames", "LoadChunkNames" })
                            {
                                if (state.GetProp<ArrayProperty<NameProperty>>(arrName) is not { } arr) continue;
                                foreach (var np in arr)
                                {
                                    if (soundNames.Contains(np.Value.Instanced))
                                        referenced.Add(np.Value.Instanced);
                                }
                            }
                        }
                    }
                }
                catch
                {
                    // Skip unreadable files; they will fail with a clear error during porting.
                }
            }
            soundNames.ExceptWith(referenced);
            return soundNames;
        }

        /// <param name="bioPOptions">The options for the BioP's WorldInfo; null for a BioA or BioS/BioSnd.</param>
        private static void PortFile(string sourcePath, string outputName, IReadOnlyDictionary<string, string> renameMap, PortOptions bioPOptions,
            bool isSoundLevel, HashSet<string> alwaysLoadSoundLevels, IReadOnlyList<string> doorSourceBioDPaths, string outputFolder, string tfcPath,
            Dictionary<string, int> tfcPayloads, LE2BioSndConverter.SingleAfcPacker afcPacker, HashSet<string> portedNames, ObjectInstanceDB donors,
            PackageCache cache, LE3MaterialRecompiler recompiler, IProgress<string> progress, List<string> report)
        {
            string sourceFileName = Path.GetFileName(sourcePath);
            string name = outputName + ".pcc";
            string reportLabel = string.Equals(sourceFileName, name, StringComparison.Ordinal) ? name : $"{sourceFileName} -> {name}";
            var openDoorSources = new List<IMEPackage>();
            try
            {
            using var source = MEPackageHandler.OpenMEPackage(sourcePath);
            if (source.Game != MEGame.LE2)
                throw new InvalidOperationException($"it is a {source.Game} package, not LE2.");
            var sourceLevel = source.FindExport(LevelPath) ?? throw new InvalidOperationException("it has no TheWorld.PersistentLevel.");
            var sourceWorld = source.FindExport("TheWorld") is { ClassName: "World" } world ? world : null;

            int convertedDelayNodes = isSoundLevel ? LE2BioSndConverter.ConvertLE2KismetBeforePort(source) : 0;

            // Clean the source in memory first, so the port never pulls LE2-only classes (or Kismet for BioP/BioA) in.
            var stripped = Strip(source, keepSequence: null, portedNames, keepKismet: isSoundLevel);

            string savePath = Path.Combine(outputFolder, name);
            MEPackageHandler.CreateEmptyLevel(savePath, MEGame.LE3);
            using var dest = MEPackageHandler.OpenMEPackage(savePath);
            var destLevel = dest.FindExport(LevelPath);
            var mainSequence = dest.FindExport(MainSequencePath);

            // The template's own WorldInfo and Model would keep the ported ones from taking their names; the port replaces them.
            // For sound sublevels that bring their own Main_Sequence, trash the template's empty Main_Sequence too so the ported sequence takes its place cleanly.
            bool keepTemplateMainSequence = !isSoundLevel || source.FindExport(MainSequencePath) == null;
            var placeholders = destLevel.GetChildren().Where(e => !keepTemplateMainSequence || e != mainSequence).ToList();
            EntryPruner.TrashEntriesAndDescendants(placeholders);
            if (!keepTemplateMainSequence)
                mainSequence = null;

            // LE2 has no unlocalized Startup.pcc; global materials/textures (like BioG_VfxMaterials.Water_Puddle) live in Startup_INT.pcc,
            // so PortLocalizationImportsMemorySafe must be enabled for imports that do not exist in LE3 to port cleanly.
            // For sound sublevels, skip TargetGameDonorDB so LE2 WwiseBanks/WwiseEvents/WwiseStreams are never replaced with mismatched LE3 donors.
            var rop = new RelinkerOptionsPackage(cache)
            {
                IsCrossGame = true,
                TargetGameDonorDB = isSoundLevel ? null : donors,
                PortImportsMemorySafe = true,
                PortLocalizationImportsMemorySafe = true
            };
            EntryImporter.ImportAndRelinkEntries(EntryImporter.PortingOption.ReplaceSingularWithRelink, sourceLevel, dest, destLevel, true, rop, out _);
            // The World isn't ported: the template's LE3 World already holds the persistent level, and porting LE2's over it relinks the
            // level a second time, breaking its actor list. LE2's World only adds ExtraReferencedObjects, cook references to the assets
            // its Kismet and pawns use (animations, heads, appearances), which this port leaves out.
            int worldExtraReferences = sourceWorld != null ? ObjectBinary.From<World>(sourceWorld).ExtraReferencedObjects.Count(o => o != 0) : 0;

            var level = ObjectBinary.From<Level>(destLevel);
            if (isSoundLevel)
            {
                // Preserve the ported sound level's Kismet sequences (filtering out any invalid/trashed references).
                var validSeqs = level.GameSequences
                    .Where(u => u > 0 && dest.TryGetUExport(u, out var se) && !se.IsTrash())
                    .ToList();
                if (validSeqs.Count == 0 && dest.FindExport(MainSequencePath) is { } portedMain && !portedMain.IsTrash())
                    validSeqs.Add(portedMain.UIndex);
                level.GameSequences = validSeqs.ToArray();
            }
            else
            {
                // The only sequence a ported BioP/BioA keeps is the template's empty Main_Sequence.
                level.GameSequences = mainSequence != null ? [mainSequence.UIndex] : [];
            }
            destLevel.WriteBinary(level);

            // When porting the main BioA, scan the level's BioD files and import their SFXDoor actors directly into this BioA
            // before stripping, material rebuild/recompile, TFC texture moving, and Wwise bank conversion so doors get all of them.
            var doorImportNotes = new List<string>();
            int doorsImported = 0;
            if (doorSourceBioDPaths is { Count: > 0 })
            {
                progress?.Report($"Scanning {doorSourceBioDPaths.Count} BioD files for doors to place in {name}");
                doorsImported = ImportBioDDoorsIntoLevel(doorSourceBioDPaths, dest, destLevel, rop, openDoorSources, doorImportNotes);
            }

            // Rotate LE2-ported door SkeletalMesh Socket_Icon* yaw by +90 deg (+16384) to match LE3's Holo_Door_*_CVFX orientation.
            FixPortedLE2DoorIconSockets(dest, rop);

            string worldInfoNote = null;
            if (bioPOptions != null && GetWorldInfo(dest) is { ClassName: "BioWorldInfo" } worldInfo)
            {
                // LE2's BioWorldInfo has neither; they're written either way, so LE3's class defaults don't decide.
                worldInfo.WriteProperty(new BoolProperty(bioPOptions.CreateAndShowWeapons, "bCreateAndShowWeapons"));
                worldInfo.WriteProperty(new BoolProperty(bioPOptions.UseCasualAppearance, "bUseCasualAppearance"));
                worldInfoNote = $"BioWorldInfo: bCreateAndShowWeapons={bioPOptions.CreateAndShowWeapons}, bUseCasualAppearance={bioPOptions.UseCasualAppearance}";

                // If a ported sound sublevel isn't controlled by any BioTriggerStream, mark it loaded/visible on BioP so it activates in LE3.
                if (alwaysLoadSoundLevels is { Count: > 0 } &&
                    worldInfo.GetProperty<ArrayProperty<ObjectProperty>>("StreamingLevels") is { } streamingLevels)
                {
                    foreach (var op in streamingLevels)
                    {
                        if (!dest.TryGetUExport(op.Value, out var ls)) continue;
                        string pkgName = ls.GetProperty<NameProperty>("PackageName")?.Value.Instanced;
                        if (pkgName != null && alwaysLoadSoundLevels.Contains(pkgName))
                        {
                            ls.WriteProperty(new BoolProperty(true, "bShouldBeLoaded"));
                            ls.WriteProperty(new BoolProperty(true, "bShouldBeVisible"));
                        }
                    }
                }
            }

            // Anything the port brought in from other LE2 packages (memory-safe import porting) gets the same treatment.
            var strippedAfterPort = Strip(dest, keepTemplateMainSequence ? mainSequence : null, portedNames, keepKismet: isSoundLevel);

            // Rewrite streaming, trigger-stream, and cross-level lighting references to the renamed level package names.
            int renamedRefs = RewriteLevelReferences(dest, renameMap);

            // Convert any ported LE2 WwiseBanks, WwiseStreams (into the single AFC), and WwiseEnvironmentSettings for LE3.
            var audioResult = LE2BioSndConverter.ConvertPortedAudio(dest, rop, afcPacker);

            string coverError = null;
            if (!isSoundLevel)
            {
                try
                {
                    PackageEditorExperimentsM.ConvertCover(source, dest);
                }
                catch (Exception e)
                {
                    coverError = e.Message;
                }
            }

            // Upstream's cross-game rebuild first: each material's LE2 graph (its own, or LE2's archived stock graph) translated for LE3, written
            // over the port and built, with its static-permutation instances, and the terrains. The fork's recompile (which recovers a stripped
            // graph from LE2's shipped shaders) is the fallback for what that can't rebuild.
            var rebuiltFromGraphs = new HashSet<ExportEntry>();
            var rebuildProblems = new List<string>();
            var notRebuilt = new List<(ExportEntry Ported, string Problem)>();
            int donorsWithShaders = 0;
            int rebuildCount = 0;
            var made = dest.Exports.Where(e => !e.IsTrash()).ToList();
            if (CrossGameMaterialRebuild.Find(dest, rop, made) is { } rebuild)
            {
                using (rebuild)
                {
                    rebuildCount = rebuild.Count;
                    progress?.Report($"Rebuilding {rebuild.Count} ported materials, instances and terrains in {name} from their graphs");
                    try
                    {
                        // (this thread owns dest; the rebuild's steps run one after another)
                        rebuild.RunAsync(progress, CancellationToken.None).GetAwaiter().GetResult();
                    }
                    catch (Exception e) when (e is not OutOfMemoryException)
                    {
                        rebuildProblems.Add($"the graph rebuild stopped: {e.Message}");
                    }
                    foreach (var (ported, problem) in rebuild.Outcomes)
                    {
                        if (problem == null) rebuiltFromGraphs.Add(ported);
                        else notRebuilt.Add((ported, problem));
                    }
                }
            }

            List<MaterialRecompileOutcome> materialOutcomes = [];
            // (reported after the fallback, which takes what it can of these)
            if (recompiler != null)
            {
                var portedFrom = LE3MaterialRecompiler.PortedSources(rop);
                var scanned = recompiler.ScanUses(dest);
                bool HasMissingUsageFlags(ExportEntry m) =>
                    m.ClassName is "Material" or "DecalMaterial"
                    && scanned.TryGetValue(m, out var foundUses)
                    && LE3MaterialUsageAdvisor.Check(m.GetProperties(), foundUses, m.ClassName).MissingFlags.Count > 0;
                var materials = portedFrom.Keys.Where(m => m.FileRef == dest && !m.IsTrash() && IsRecompilable(m) && !rebuiltFromGraphs.Contains(m)
                        && LE3MaterialRecompiler.NeedsRecompileAfterPort(m, portedFrom[m]))
                    .Concat(dest.Exports.Where(m => !m.IsTrash() && !m.IsDefaultObject && HasMissingUsageFlags(m)))
                    .Distinct().ToList();
                // (what the fallback recompiles, it reports; an LE3 donor that came with its shaders needs neither)
                donorsWithShaders = notRebuilt.RemoveAll(n => !materials.Contains(n.Ported) &&
                    portedFrom.TryGetValue(n.Ported, out var from) && !LE3MaterialRecompiler.NeedsRecompileAfterPort(n.Ported, from));
                notRebuilt.RemoveAll(n => materials.Contains(n.Ported));
                if (materials.Count > 0)
                {
                    progress?.Report($"Recompiling {materials.Count} materials in {name}");
                    IEnumerable<LE3MaterialUsage> Uses(ExportEntry baseMaterial)
                    {
                        // LE2 materials are used with static lighting unless they say otherwise; LE3's aren't.
                        var uses = scanned.TryGetValue(baseMaterial, out var found) ? found.ToList() : [];
                        bool fromLE2 = !portedFrom.TryGetValue(baseMaterial, out var from) || from.Game != dest.Game;
                        if (fromLE2 && baseMaterial.GetProperty<BoolProperty>("bUsedWithStaticLighting")?.Value != false &&
                            baseMaterial.GetProperty<EnumProperty>("LightingModel")?.Value.Name != "MLM_Unlit")
                            uses.AddRange(LE3MaterialUsageAdvisor.LightmappedStaticMesh(simpleLightMaps: true));
                        return uses;
                    }
                    materialOutcomes = recompiler.Recompile(materials, Uses, progress,
                        sourceOf: m => portedFrom.TryGetValue(m, out var from) ? from : null);
                }
            }

            int texturesMoved = 0;
            var textureFailures = new List<string>();
            if (tfcPath != null)
            {
                progress?.Report($"Moving {name}'s textures to {Path.GetFileName(tfcPath)}");
                var cubemapFaces = new HashSet<int>();
                foreach (var cube in dest.Exports.Where(e => !e.IsTrash() && e.ClassName == "TextureCube"))
                {
                    foreach (var prop in cube.GetProperties().OfType<ObjectProperty>())
                        if (prop.Name.Name.StartsWith("Face", StringComparison.Ordinal) && prop.Value > 0)
                            cubemapFaces.Add(prop.Value);
                }
                foreach (var texture in dest.Exports.Where(e => e.IsTexture() && !cubemapFaces.Contains(e.UIndex) && ShouldMoveToTfc(e)).ToList())
                {
                    try
                    {
                        if (TextureCacheMover.MoveToCache(texture, tfcPath, tfcPayloads) > 0) texturesMoved++;
                    }
                    catch (Exception e)
                    {
                        textureFailures.Add($"{texture.InstancedFullPath}: {e.Message}");
                    }
                }
            }

            // Clear stale source-game TFC properties on textures whose mips are all package-stored (e.g. small LE2 DLC placeholders).
            foreach (var texture in dest.Exports.Where(e => !e.IsTrash() && e.IsTexture()))
            {
                if (texture.GetProperty<NameProperty>("TextureFileCacheName") == null) continue;
                try
                {
                    var mips = new Texture2D(texture).Mips.Where(m => m.storageType != StorageTypes.empty).ToList();
                    if (mips.Count > 0 && mips.All(m => m.IsPackageStored))
                    {
                        var props = texture.GetProperties();
                        props.RemoveNamedProperty("TextureFileCacheName");
                        props.RemoveNamedProperty("TFCFileGuid");
                        texture.WriteProperties(props);
                    }
                }
                catch
                {
                    // Skip unreadable textures.
                }
            }

            // LE3 donors can come from installed mods, whose textures stay in those mods' TFCs.
            var modTfcs = dest.Exports.Where(e => e.IsTexture())
                .Select(e => e.GetProperty<NameProperty>("TextureFileCacheName")?.Value.Name)
                .Where(n => n != null && n.StartsWith("Textures_DLC_MOD_", StringComparison.OrdinalIgnoreCase)
                            && !string.Equals(n, Path.GetFileNameWithoutExtension(tfcPath), StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            dest.Save();

            // Report
            int materialsFailed = materialOutcomes.Count(o => !o.Success);
            if (isSoundLevel)
            {
                int totalStreams = audioResult.StreamsPacked + audioResult.StreamsReused;
                report.Add($"{reportLabel}: ported (kept volumes and Kismet sequences). Converted {audioResult.BanksConverted} soundbanks"
                           + (audioResult.BankBusOverridesRemapped > 0 ? $" ({audioResult.BankBusOverridesRemapped} bus IDs remapped for LE3)" : "")
                           + (totalStreams > 0 && afcPacker != null ? $", packed {totalStreams} streams into {Path.GetFileName(afcPacker.AfcPath)}" : "")
                           + (audioResult.EnvironmentsRemapped > 0 ? $", remapped {audioResult.EnvironmentsRemapped} reverb environments" : "")
                           + (convertedDelayNodes > 0 ? $", converted {convertedDelayNodes} BioSeqAct_Delay nodes to SeqAct_Delay" : "")
                           + (stripped.LE2OnlyCount + strippedAfterPort.LE2OnlyCount > 0 ? $", removed {stripped.LE2OnlyCount + strippedAfterPort.LE2OnlyCount} LE2-only objects" : "")
                           + (renamedRefs > 0 ? $", updated {renamedRefs} level name references" : "") + ".");
            }
            else
            {
                report.Add($"{reportLabel}: ported. Removed {stripped.Sequences} Kismet objects (sequences and their classes) and {stripped.LE2OnlyCount} LE2-only objects"
                           + (strippedAfterPort.Total > 0 ? $", plus {strippedAfterPort.Total} more the port brought in from other LE2 packages" : "")
                           + (doorsImported > 0 ? $", imported {doorsImported} BioD door{(doorsImported == 1 ? "" : "s")}" : "")
                           + (renamedRefs > 0 ? $", updated {renamedRefs} level name references" : "")
                           + $". Rebuilt {rebuiltFromGraphs.Count} of {rebuildCount} materials, instances and terrains from their graphs"
                           + $", and recompiled {materialOutcomes.Count - materialsFailed} of the {materialOutcomes.Count} others from LE2's shaders"
                           + (donorsWithShaders > 0 ? $" ({donorsWithShaders} more are LE3 donors that came with their shaders)" : "")
                           + (tfcPath != null ? $", moved {texturesMoved} textures to {Path.GetFileName(tfcPath)}" : "") + ".");
            }
            if (worldInfoNote != null)
                report.Add($"    {worldInfoNote}");
            foreach (string doorNote in doorImportNotes)
                report.Add($"    {doorNote}");
            foreach (string warning in audioResult.Warnings)
                report.Add($"    audio: {warning}");
            foreach (var (className, count) in stripped.LE2OnlyClasses.Concat(strippedAfterPort.LE2OnlyClasses)
                         .GroupBy(p => p.Key).Select(g => (g.Key, g.Sum(p => p.Value))).OrderByDescending(p => p.Item2))
                report.Add($"    removed LE2-only {className} x{count}");
            foreach (string modTfc in modTfcs)
                report.Add($"    uses LE3 donor textures stored in {modTfc}.tfc: that mod must be installed, or port those textures in");
            if (worldExtraReferences > 0)
                report.Add($"    left out the World's {worldExtraReferences} extra references (LE2 cook references for Kismet and pawn assets)");
            foreach (string dropped in stripped.DroppedStreamingLevels)
                report.Add($"    removed streaming level {dropped} (not ported)");
            foreach (var failure in stripped.CleanupFailures.Concat(strippedAfterPort.CleanupFailures))
                report.Add($"    could not clear references to removed objects in {failure}");
            // The relinker notes each object that lost LE2-only properties; one line says that.
            const string removedPropsNote = "Some properties were removed from this object because they do not exist in LE3!";
            int lostProperties = rop.RelinkReport.Count(r => r.Message?.EndsWith(removedPropsNote) == true);
            if (lostProperties > 0)
                report.Add($"    {lostProperties} objects lost properties LE3 doesn't have");
            foreach (var relink in rop.RelinkReport.Where(r => r.Message?.EndsWith(removedPropsNote) != true))
                report.Add($"    relink: {relink.Message}");
            if (coverError != null)
                report.Add($"    cover conversion failed: {coverError}");
            foreach (string problem in rebuildProblems.Concat(notRebuilt.Select(n => $"{n.Ported.InstancedFullPath}: {n.Problem}")))
                report.Add($"    not rebuilt: {problem}");
            foreach (var outcome in materialOutcomes.Where(o => !o.Success))
                report.Add($"    material: {outcome}");
            foreach (string failure in textureFailures)
                report.Add($"    texture not moved: {failure}");
            }
            finally
            {
                foreach (var openDoorSource in openDoorSources)
                    openDoorSource.Dispose();
            }
        }

        /// <summary>
        /// Scans <paramref name="bioDPaths"/> for <c>SFXDoor</c> actors in each package's persistent level and imports them into
        /// <paramref name="dest"/>'s <paramref name="destLevel"/> (stripping navigation-marker and cross-level actor/Kismet references
        /// first so unrelated BioD content is never pulled in). BioD packages that contributed doors are appended to
        /// <paramref name="openDoorSources"/> so their entries in <paramref name="rop"/>'s CrossPackageMap stay valid until
        /// material rebuild/recompile and audio conversion finish.
        /// </summary>
        internal static int ImportBioDDoorsIntoLevel(IReadOnlyList<string> bioDPaths, IMEPackage dest, ExportEntry destLevel,
            RelinkerOptionsPackage rop, List<IMEPackage> openDoorSources, List<string> notes)
        {
            var levelBin = ObjectBinary.From<Level>(destLevel);
            var existingLocations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (int actorUIndex in levelBin.Actors)
            {
                if (dest.TryGetUExport(actorUIndex, out var existing) && !existing.IsTrash() && !existing.IsDefaultObject && existing.IsA("SFXDoor"))
                    existingLocations.Add(GetDoorDedupeKey(existing));
            }

            var usedChildNames = destLevel.GetChildren()
                .Where(e => !e.IsTrash())
                .Select(e => e.ObjectName.Instanced)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var mergedCrossPackageEntries = new List<KeyValuePair<IEntry, IEntry>>();
            int totalImported = 0;
            foreach (string bioDPath in bioDPaths)
            {
                if (string.IsNullOrWhiteSpace(bioDPath) || !File.Exists(bioDPath))
                    continue;

                IMEPackage bioD = null;
                bool keepOpen = false;
                try
                {
                    bioD = MEPackageHandler.OpenMEPackage(bioDPath);
                    if (bioD.Game != MEGame.LE2)
                        continue;

                    var bioDLevel = bioD.FindExport(LevelPath);
                    if (bioDLevel == null)
                        continue;

                    var bioDLevelBin = ObjectBinary.From<Level>(bioDLevel);
                    var doors = new List<ExportEntry>();
                    foreach (int actorUIndex in bioDLevelBin.Actors)
                    {
                        if (bioD.TryGetUExport(actorUIndex, out var actor) && !actor.IsTrash() && !actor.IsDefaultObject && actor.IsA("SFXDoor"))
                            doors.Add(actor);
                    }
                    if (doors.Count == 0)
                        continue;

                    int importedFromThisBioD = 0;
                    foreach (var sourceDoor in doors)
                    {
                        string dedupeKey = GetDoorDedupeKey(sourceDoor);
                        if (!existingLocations.Add(dedupeKey))
                            continue;

                        SanitizeDoorBeforeImport(sourceDoor);

                        // Ensure the door's ObjectName does not collide with any existing actor in destLevel (multiple BioDs start at SFXDoor_0).
                        string baseName = sourceDoor.ObjectName.Name;
                        if (usedChildNames.Contains(sourceDoor.ObjectName.Instanced))
                        {
                            string uniqueInstanced = AllocateUniqueChildName(baseName, usedChildNames);
                            sourceDoor.ObjectName = NameReference.FromInstancedString(uniqueInstanced);
                        }
                        else
                        {
                            usedChildNames.Add(sourceDoor.ObjectName.Instanced);
                        }

                        // Each ImportAndRelinkEntries call MUST use its own RelinkerOptionsPackage because Relinker.RelinkAll
                        // relinks every entry in CrossPackageMap; reusing one would re-relink already-relinked exports.
                        var doorRop = new RelinkerOptionsPackage(rop.Cache)
                        {
                            IsCrossGame = rop.IsCrossGame,
                            TargetGameDonorDB = rop.TargetGameDonorDB,
                            PortImportsMemorySafe = rop.PortImportsMemorySafe,
                            PortLocalizationImportsMemorySafe = rop.PortLocalizationImportsMemorySafe
                        };
                        EntryImporter.ImportAndRelinkEntries(EntryImporter.PortingOption.CloneAllDependencies, sourceDoor, dest, destLevel, true, doorRop, out var portedEntry);
                        if (portedEntry is ExportEntry portedDoor && !portedDoor.IsTrash())
                        {
                            if (!levelBin.Actors.Contains(portedDoor.UIndex))
                                levelBin.Actors.Add(portedDoor.UIndex);
                            foreach (var kv in doorRop.CrossPackageMap)
                                mergedCrossPackageEntries.Add(kv);
                            rop.RelinkReport.AddRange(doorRop.RelinkReport);
                            importedFromThisBioD++;
                            totalImported++;
                        }
                    }

                    if (importedFromThisBioD > 0)
                    {
                        keepOpen = true;
                        openDoorSources.Add(bioD);
                        notes.Add($"imported {importedFromThisBioD} door{(importedFromThisBioD == 1 ? "" : "s")} from {Path.GetFileName(bioDPath)}");
                    }
                }
                catch (Exception e)
                {
                    notes.Add($"could not import doors from {Path.GetFileName(bioDPath)}: {e.Message}");
                }
                finally
                {
                    if (!keepOpen)
                        bioD?.Dispose();
                }
            }

            if (totalImported > 0)
            {
                destLevel.WriteBinary(levelBin);
                // Merge door CrossPackageMap entries into the main rop AFTER all ImportAndRelinkEntries calls have completed,
                // so CrossGameMaterialRebuild, LE3MaterialRecompiler, and LE2BioSndConverter know the LE2 sources of door assets.
                foreach (var (src, dst) in mergedCrossPackageEntries)
                    rop.CrossPackageMap.TryAdd(src, dst);
            }

            return totalImported;
        }

        private static string GetDoorDedupeKey(ExportEntry door)
        {
            var loc = door.GetProperty<StructProperty>("Location") ?? door.GetProperty<StructProperty>("location");
            long x = loc != null ? (long)Math.Round(loc.GetProp<FloatProperty>("X")?.Value ?? 0f) : 0;
            long y = loc != null ? (long)Math.Round(loc.GetProp<FloatProperty>("Y")?.Value ?? 0f) : 0;
            long z = loc != null ? (long)Math.Round(loc.GetProp<FloatProperty>("Z")?.Value ?? 0f) : 0;
            string arch = door.Archetype?.InstancedFullPath ?? door.ClassName;
            return $"{x},{y},{z}|{arch}";
        }

        private static string AllocateUniqueChildName(string baseName, HashSet<string> usedChildNames)
        {
            for (int index = 0; ; index++)
            {
                string candidate = $"{baseName}_{index}";
                if (usedChildNames.Add(candidate))
                    return candidate;
            }
        }

        /// <summary>
        /// Clears references on <paramref name="door"/> and its subobjects that point to unrelated BioD level actors
        /// (such as <c>SFXDoorMarker</c> navigation points via <c>m_aDoorMarker</c>, or Kismet <c>SequenceObject</c>s via
        /// <c>GeneratedEvents</c>), so porting the door never drags BioD navigation graphs or sequences into the main BioA.
        /// </summary>
        private static void SanitizeDoorBeforeImport(ExportEntry door)
        {
            var pkg = door.FileRef;
            var doorSubtree = door.GetAllDescendants().Append(door).Select(e => e.UIndex).ToHashSet();

            bool IsExternalLevelOrKismetRef(int uIndex)
            {
                if (uIndex <= 0 || doorSubtree.Contains(uIndex))
                    return false;
                if (!pkg.TryGetUExport(uIndex, out var target))
                    return false;
                return target.InstancedFullPath.StartsWith(LevelPath + ".", StringComparison.OrdinalIgnoreCase)
                       || target.IsA("SequenceObject");
            }

            foreach (var node in door.GetAllDescendants().Append(door).OfType<ExportEntry>())
            {
                PropertyCollection props;
                try
                {
                    props = node.GetProperties();
                }
                catch
                {
                    continue;
                }

                bool changed = false;
                if (node == door)
                {
                    if (props.RemoveNamedProperty("m_aDoorMarker")) changed = true;
                    if (props.RemoveNamedProperty("GeneratedEvents")) changed = true;
                    if (props.RemoveNamedProperty("LatentActions")) changed = true;

                    // LE2 BioD doors that relied on BioD Kismet to open set m_bOpenWhenInteractedWhileUnlocked = False.
                    // Without BioD Kismet, pressing Open does nothing unless we allow direct opening when unlocked.
                    bool archDisablesOpen = door.Archetype is ExportEntry archExp &&
                                            archExp.GetProperty<BoolProperty>("m_bOpenWhenInteractedWhileUnlocked")?.Value == false;
                    if (props.GetProp<BoolProperty>("m_bOpenWhenInteractedWhileUnlocked")?.Value == false)
                    {
                        if (archDisablesOpen)
                            props.AddOrReplaceProp(new BoolProperty(true, "m_bOpenWhenInteractedWhileUnlocked"));
                        else
                            props.RemoveNamedProperty("m_bOpenWhenInteractedWhileUnlocked");
                        changed = true;
                    }
                    else if (archDisablesOpen && props.GetProp<BoolProperty>("m_bOpenWhenInteractedWhileUnlocked") == null)
                    {
                        props.AddOrReplaceProp(new BoolProperty(true, "m_bOpenWhenInteractedWhileUnlocked"));
                        changed = true;
                    }
                }

                if (ClearExternalObjectRefs(props, IsExternalLevelOrKismetRef))
                    changed = true;

                if (changed)
                    node.WriteProperties(props);
            }
        }

        /// <summary>
        /// LE2's door hologram particle systems faced local +Y, whereas LE3's <c>Holo_Door_*_CVFX</c> faces local +X (+90° yaw).
        /// For every <c>Socket_Icon*</c> socket on a door <c>SkeletalMesh</c> in <paramref name="dest"/> whose local +Y points
        /// outward (LE2 orientation) rather than local +X (LE3 orientation), shifts <c>RelativeRotation.Yaw</c> by <c>+16384</c>
        /// (mod 65536). Because the check is geometric and idempotent, it fixes both freshly ported LE2 meshes and previously
        /// ported mod-donor meshes while leaving official LE3 door meshes untouched.
        /// </summary>
        internal static int FixPortedLE2DoorIconSockets(IMEPackage dest, RelinkerOptionsPackage rop)
        {
            var fromLe2 = new HashSet<ExportEntry>();
            var fromLe3 = new HashSet<ExportEntry>();
            if (rop?.CrossPackageMap != null)
            {
                foreach (var (src, dst) in rop.CrossPackageMap)
                {
                    if (src is ExportEntry srcExp && dst is ExportEntry dstExp && dstExp.FileRef == dest)
                    {
                        if (srcExp.Game == MEGame.LE2) fromLe2.Add(dstExp);
                        else if (srcExp.Game == dest.Game) fromLe3.Add(dstExp);
                    }
                }
            }

            // Collect SkeletalMeshes used by any SFXDoor (or SFXDoor archetype) in dest.
            var doorMeshes = new HashSet<ExportEntry>();
            foreach (var door in dest.Exports.Where(e => !e.IsTrash() && !e.IsDefaultObject && e.IsA("SFXDoor")))
            {
                void CollectFrom(ExportEntry owner)
                {
                    if (owner == null) return;
                    if (owner.GetProperty<ObjectProperty>("SkeletalMeshComponent")?.ResolveToEntry(dest) is ExportEntry skc &&
                        skc.GetProperty<ObjectProperty>("SkeletalMesh")?.ResolveToEntry(dest) is ExportEntry skm &&
                        !skm.IsTrash())
                    {
                        doorMeshes.Add(skm);
                    }
                }
                CollectFrom(door);
                if (door.Archetype is ExportEntry arch)
                    CollectFrom(arch);
            }

            int adjusted = 0;
            foreach (var skm in doorMeshes)
            {
                bool meshFromLe2 = fromLe2.Contains(skm);
                bool meshFromLe3 = fromLe3.Contains(skm);

                var socketsProp = skm.GetProperty<ArrayProperty<ObjectProperty>>("Sockets");
                if (socketsProp == null)
                    continue;

                foreach (var socketOp in socketsProp)
                {
                    if (!dest.TryGetUExport(socketOp.Value, out var socket) || socket.IsTrash())
                        continue;

                    string socketName = socket.GetProperty<NameProperty>("SocketName")?.Value.Instanced;
                    if (string.IsNullOrEmpty(socketName) || !socketName.StartsWith("Socket_Icon", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var props = socket.GetProperties();
                    var rot = props.GetProp<StructProperty>("RelativeRotation");
                    int pitch = rot?.GetProp<IntProperty>("Pitch")?.Value ?? 0;
                    int yaw = rot?.GetProp<IntProperty>("Yaw")?.Value ?? 0;
                    int roll = rot?.GetProp<IntProperty>("Roll")?.Value ?? 0;

                    var loc = props.GetProp<StructProperty>("RelativeLocation");
                    float lx = loc?.GetProp<FloatProperty>("X")?.Value ?? 0f;
                    float ly = loc?.GetProp<FloatProperty>("Y")?.Value ?? 0f;
                    float horizLen = MathF.Sqrt(lx * lx + ly * ly);

                    bool shouldRotate;
                    if (pitch == 0 && roll == 0 && horizLen > 1f)
                    {
                        // Unreal yaw rotates local +X toward +Y: +X = (cos, sin), +Y = (-sin, cos).
                        // In LE2, +Y points outward along (lx, ly); in LE3, +X points outward along (lx, ly).
                        double rad = yaw * (2.0 * Math.PI / 65536.0);
                        double cos = Math.Cos(rad);
                        double sin = Math.Sin(rad);
                        double nx = lx / horizLen;
                        double ny = ly / horizLen;
                        double dotForwardX = cos * nx + sin * ny;
                        double dotForwardY = -sin * nx + cos * ny;
                        shouldRotate = dotForwardY > 0.7 && Math.Abs(dotForwardX) < 0.5;
                    }
                    else
                    {
                        // Fallback when RelativeLocation is absent or socket has non-zero pitch/roll: rely on source game.
                        shouldRotate = !meshFromLe3 && !fromLe3.Contains(socket) && (fromLe2.Count == 0 || meshFromLe2 || fromLe2.Contains(socket));
                    }

                    if (!shouldRotate)
                        continue;

                    int newYaw = (yaw + 16384) & 0xFFFF;
                    props.AddOrReplaceProp(CommonStructs.RotatorProp(pitch, newYaw, roll, "RelativeRotation"));
                    socket.WriteProperties(props);
                    adjusted++;
                }
            }

            return adjusted;
        }

        private static bool ClearExternalObjectRefs(PropertyCollection props, Func<int, bool> shouldClear)
        {
            bool changed = false;
            foreach (var prop in props)
            {
                switch (prop)
                {
                    case ObjectProperty op when shouldClear(op.Value):
                        op.Value = 0;
                        changed = true;
                        break;
                    case ArrayProperty<ObjectProperty> objArr:
                        int before = objArr.Count;
                        for (int i = objArr.Count - 1; i >= 0; i--)
                        {
                            if (shouldClear(objArr[i].Value))
                                objArr.RemoveAt(i);
                        }
                        if (objArr.Count != before)
                            changed = true;
                        break;
                    case StructProperty st:
                        if (ClearExternalObjectRefs(st.Properties, shouldClear))
                            changed = true;
                        break;
                    case ArrayProperty<StructProperty> structArr:
                        foreach (var item in structArr)
                        {
                            if (ClearExternalObjectRefs(item.Properties, shouldClear))
                                changed = true;
                        }
                        break;
                }
            }
            return changed;
        }

        private sealed record StripResult(int Sequences, Dictionary<string, int> LE2OnlyClasses, List<string> DroppedStreamingLevels, List<string> CleanupFailures)
        {
            public int LE2OnlyCount => LE2OnlyClasses.Values.Sum();
            public int Total => Sequences + LE2OnlyCount + DroppedStreamingLevels.Count;
        }

        /// <summary>
        /// Removes every entry of an LE2-only class (and what is under them, or based on them), the streaming levels for packages
        /// that aren't being ported, and (unless <paramref name="keepKismet"/> is true) every Kismet object except
        /// <paramref name="keepSequence"/>. The level's actor and sequence lists and the WorldInfo's lists are compacted;
        /// any other reference to them is cleared.
        /// </summary>
        private static StripResult Strip(IMEPackage package, ExportEntry keepSequence, HashSet<string> portedNames, bool keepKismet = false)
        {
            var le2Only = LE2OnlyClasses.Value;
            bool IsLE2Only(IEntry e) => le2Only.Contains(e.ClassName) || e.ClassName == "Class" && le2Only.Contains(e.ObjectName.Name);

            int sequences = 0;
            var classCounts = new Dictionary<string, int>();
            var dropped = new List<string>();
            var remove = new HashSet<IEntry>();
            // Kismet classes too: LE2 cooks the SFXGameContent sequence action classes, with their script, into its levels.
            var keepClass = keepSequence?.Class;
            bool IsKismetClass(IEntry e) => !keepKismet && e.ClassName == "Class" && e != keepClass && e.InheritsFrom("SequenceObject");
            foreach (var import in package.Imports.Where(i => !i.IsTrash() && (IsLE2Only(i) || IsKismetClass(i))))
                remove.Add(import);
            foreach (var export in package.Exports)
            {
                if (export == keepSequence || export.IsTrash()) continue;
                if (IsLE2Only(export))
                {
                    remove.Add(export);
                    string key = export.ClassName == "Class" ? $"class {export.ObjectName.Name}" : export.ClassName;
                    classCounts[key] = classCounts.GetValueOrDefault(key) + 1;
                }
                else if (!keepKismet && (export.IsA("SequenceObject") || IsKismetClass(export)))
                {
                    remove.Add(export);
                    sequences++;
                }
            }

            var worldInfo = GetWorldInfo(package);
            if (worldInfo?.GetProperty<ArrayProperty<ObjectProperty>>("StreamingLevels") is { } streaming)
            {
                foreach (var levelStreaming in streaming)
                {
                    if (!package.TryGetUExport(levelStreaming.Value, out var streamingExport)) continue;
                    string streamed = StreamedPackageName(package, levelStreaming.Value);
                    if (streamed != null && !portedNames.Contains(streamed) && remove.Add(streamingExport))
                        dropped.Add(streamed);
                }
            }

            // Everything under a removed entry goes with it, and so does anything whose archetype is removed.
            var removeAll = new HashSet<IEntry>(remove);
            foreach (var entry in remove)
                removeAll.UnionWith(entry.GetAllDescendants());
            bool grew;
            do
            {
                grew = false;
                foreach (var export in package.Exports)
                {
                    if (export.Archetype is { } archetype && removeAll.Contains(archetype) && removeAll.Add(export))
                    {
                        removeAll.UnionWith(export.GetAllDescendants());
                        grew = true;
                    }
                }
            } while (grew);

            if (removeAll.Count == 0)
                return new StripResult(0, classCounts, dropped, []);

            var removedIndexes = removeAll.Select(e => e.UIndex).ToHashSet();
            if (package.FindExport(LevelPath) is { ClassName: "Level" } levelExport)
            {
                var level = ObjectBinary.From<Level>(levelExport);
                level.Actors.RemoveAll(removedIndexes.Contains);
                level.GameSequences = level.GameSequences.Where(s => !removedIndexes.Contains(s)).ToArray();
                levelExport.WriteBinary(level);
            }
            // Deepest first, so paths stay valid while trashing (what TrashEntriesAndDescendants does).
            EntryPruner.TrashEntries(package, removeAll.OrderByDescending(e => e.InstancedFullPath.Count(c => c == '.')).ToList());
            var cleanup = ReferenceIssueCleaner.RemoveBadReferences(package);
            return new StripResult(sequences, classCounts, dropped, cleanup.Failures.Select(f => f.Message).ToList());
        }

        private static ExportEntry GetWorldInfo(IMEPackage package)
        {
            if (package.FindExport(LevelPath) is not { ClassName: "Level" } levelExport) return null;
            var level = ObjectBinary.From<Level>(levelExport);
            return level.Actors.Count > 0 && package.TryGetUExport(level.Actors[0], out var worldInfo) ? worldInfo : null;
        }

        private static string StreamedPackageName(IMEPackage package, int levelStreamingUIndex) =>
            package.TryGetUExport(levelStreamingUIndex, out var levelStreaming)
                ? levelStreaming.GetProperty<NameProperty>("PackageName")?.Value.Instanced
                : null;

        /// <summary>
        /// Rewrites every property referencing a renamed level package (e.g. LevelStreaming.PackageName,
        /// BioTriggerStream.StreamingStates InChunkName/VisibleChunkNames/LoadChunkNames, and
        /// LightComponent.OtherLevelsToAffect) so streamed levels resolve to their new package names.
        /// </summary>
        public static int RewriteLevelReferences(IMEPackage package, IReadOnlyDictionary<string, string> renameMap)
        {
            if (renameMap == null || renameMap.Count == 0) return 0;

            int totalUpdated = 0;
            foreach (var export in package.Exports)
            {
                if (export.IsTrash() || export.IsDefaultObject || export.ClassName == "ShaderCache")
                    continue;
                PropertyCollection props;
                try
                {
                    props = export.GetProperties();
                }
                catch
                {
                    continue;
                }
                int updated = RewriteProperties(props, renameMap);
                if (updated > 0)
                {
                    export.WriteProperties(props);
                    totalUpdated += updated;
                }
            }

            if (package is MEPackage mePackage && mePackage.AdditionalPackagesToCook.Count > 0)
            {
                for (int i = 0; i < mePackage.AdditionalPackagesToCook.Count; i++)
                {
                    if (renameMap.TryGetValue(mePackage.AdditionalPackagesToCook[i], out string renamed))
                    {
                        mePackage.AdditionalPackagesToCook[i] = renamed;
                        totalUpdated++;
                    }
                }
            }

            return totalUpdated;
        }

        private static int RewriteProperties(PropertyCollection props, IReadOnlyDictionary<string, string> renameMap)
        {
            int updated = 0;
            foreach (var prop in props)
            {
                switch (prop)
                {
                    case NameProperty np when renameMap.TryGetValue(np.Value.Instanced, out string renamed):
                        np.Value = NameReference.FromInstancedString(renamed);
                        updated++;
                        break;
                    case ArrayProperty<NameProperty> nameArray:
                        foreach (var item in nameArray)
                        {
                            if (renameMap.TryGetValue(item.Value.Instanced, out string renamed))
                            {
                                item.Value = NameReference.FromInstancedString(renamed);
                                updated++;
                            }
                        }
                        break;
                    case StrProperty sp when sp.Value != null && renameMap.TryGetValue(sp.Value, out string renamed):
                        sp.Value = renamed;
                        updated++;
                        break;
                    case ArrayProperty<StrProperty> strArray:
                        foreach (var item in strArray)
                        {
                            if (item.Value != null && renameMap.TryGetValue(item.Value, out string renamed))
                            {
                                item.Value = renamed;
                                updated++;
                            }
                        }
                        break;
                    case StructProperty st:
                        updated += RewriteProperties(st.Properties, renameMap);
                        break;
                    case ArrayProperty<StructProperty> structArray:
                        foreach (var item in structArray)
                            updated += RewriteProperties(item.Properties, renameMap);
                        break;
                }
            }
            return updated;
        }

        private static bool IsRecompilable(ExportEntry e) =>
            !e.IsDefaultObject && (e.ClassName is "Material" or "DecalMaterial" ||
                                   e.IsA("MaterialInstance") && e.GetProperty<BoolProperty>("bHasStaticPermutationResource")?.Value == true);

        /// <summary>
        /// Textures whose mips are all in the package. Ones already in a TFC (LE3 donors) keep it; TextureCube faces and
        /// ShadowMapTexture2D exports always stay package-stored (UE3 cannot stream cubemap faces from a TFC, and vanilla LE3
        /// keeps every direct shadow-factor ShadowMapTexture2D package-stored with NeverStream=True). LightMapTexture2D moves
        /// only at 1024x1024 and up with a streamable mip chain (> 6 mips); other textures keep their six smallest mips.
        /// </summary>
        private static bool ShouldMoveToTfc(ExportEntry texture)
        {
            if (TextureCacheMover.IsCubemapFace(texture) || texture.ClassName == "ShadowMapTexture2D") return false;
            try
            {
                var mips = new Texture2D(texture).Mips.Where(m => m.storageType != StorageTypes.empty).ToList();
                if (mips.Count <= 6 || !mips.All(m => m.IsPackageStored)) return false;
                if (!TextureCacheMover.IsBakedLighting(texture)) return true;
                var top = mips[0];
                return top.width >= 1024 && top.height >= 1024;
            }
            catch
            {
                return false;
            }
        }
    }
}
