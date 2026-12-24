using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows;
using LegendaryExplorer.Tools.AssetDatabase.Scanners;
using LegendaryExplorerCore.Coalesced;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.ObjectInfo;
using LegendaryExplorerCore.UnrealScript;
using MessageBox = LegendaryExplorer.SharedUI.ThemedMessageBox;

namespace LegendaryExplorer.Tools.AssetDatabase
{
    public sealed record AssetDBScanOptions(bool ScanCRC, MELocalization Localization = MELocalization.INT);

    /// <summary>
    /// Caches info about the export being scanned, containing expensive calls such as GetProperties, IsDefault, etc.
    /// When backed by a lazy-loaded package, streams only the export's property section into a reusable pooled buffer
    /// so unused binary payloads (e.g. ShaderCache, Texture2D, StaticMesh, WwiseBank) are neither decompressed nor allocated.
    /// </summary>
    internal sealed class ExportScanInfo : IDisposable
    {
        private readonly ILazyLoadPackage _lazyPackage;
        private byte[] _exportBuffer;
        private int _exportBufferLength;
        private byte[] _auxBuffer;

        public ExportScanInfo(ExportEntry export, string fileName, int fileKey, bool isMod, bool isDlc, ILazyLoadPackage lazyPackage = null, string className = null, int precomputedPropStart = -1, bool? isMaterialInstance = null)
        {
            _lazyPackage = lazyPackage;
            FileName = fileName;
            FileKey = fileKey;
            IsMod = isMod;
            IsDlc = isDlc;
            if (export is not null)
            {
                SetExport(export, className, precomputedPropStart, isMaterialInstance);
            }
        }

        private ExportEntry export;
        public ExportEntry Export
        {
            get => export;
            set => SetExport(value, className: null, precomputedPropStart: -1, isMaterialInstance: null);
        }

        public void SetExport(ExportEntry value, string className, int precomputedPropStart, bool? isMaterialInstance)
        {
            export = value;
            assetKey = null;
            props = null;
            _objectNameInstanced = null;
            HasTopLevelTagProperty = false;
            HasPrecomputedStringRefProbe = false;
            MayContainStringRefs = false;
            ClassName = className ?? export.ClassName;
            IsDefault = export?.IsDefaultObject == true;
            _isMaterialInstance = isMaterialInstance;

            if (_lazyPackage is null || export.IsDataLoaded())
            {
                PropertyStart = export.IsClass ? 4 : (precomputedPropStart >= 0 ? precomputedPropStart : export.GetPropertyStart());
                PropsEnd = export.IsClass ? 4 : -1;
                HasFullExportData = true;
                _exportBufferLength = 0;
            }
            else
            {
                int read = _lazyPackage.ReadExportPropertiesIntoBuffer(export, ref _exportBuffer, out int propStart, out int propsEnd, out bool isFullData, precomputedPropStart);
                if (read < 0)
                {
                    _lazyPackage.LoadExport(export);
                    PropertyStart = export.IsClass ? 4 : (precomputedPropStart >= 0 ? precomputedPropStart : export.GetPropertyStart());
                    PropsEnd = export.IsClass ? 4 : -1;
                    HasFullExportData = true;
                    _exportBufferLength = 0;
                }
                else
                {
                    _exportBufferLength = read;
                    PropertyStart = propStart;
                    PropsEnd = propsEnd;
                    HasFullExportData = isFullData;
                }
            }
        }

        public int FileKey { get; }
        public bool IsMod { get; }
        public bool IsDlc { get; }
        public string FileName { get; }

        private string _objectNameInstanced;
        public string ObjectNameInstanced => _objectNameInstanced ??= export.ObjectName.Instanced;

        public bool IsDefault { get; private set; }
        public string ClassName { get; private set; }
        public FileLib FileLib { get; set; }
        public bool HasTopLevelTagProperty { get; set; }
        public bool HasPrecomputedStringRefProbe { get; set; }
        public bool MayContainStringRefs { get; set; }
        public int PropertyStart { get; private set; }
        public int PropsEnd { get; set; }
        public bool HasFullExportData { get; private set; }

        private bool? _isMaterialInstance;
        public bool IsMaterialInstance => _isMaterialInstance ??= export.IsA("MaterialInstance");

        public ReadOnlySpan<byte> DataReadOnly =>
            export.IsDataLoaded() ? export.DataReadOnly : _exportBuffer.AsSpan(0, _exportBufferLength);

        //This is usually not needed, and creates many gigabytes of string allocations if done on every single export
        private string assetKey;
        public string AssetKey => assetKey ??= export.InstancedFullPath.ToLowerInvariant();

        //Since ExportEntry:GetProperties() is very expensive,
        //we lazy load it so that we don't pay the price on exports where we don't need it.
        //(This reduces the percentage of database generation time spent on getting properties from ~60% to ~10%!)
        private PropertyCollection props;
        public PropertyCollection Properties
        {
            get
            {
                if (props is null)
                {
                    if (export.IsDataLoaded())
                    {
                        props = export.GetProperties(propStartPos: PropertyStart);
                    }
                    else
                    {
                        props = export.GetPropertiesFromBuffer(_exportBuffer, 0, _exportBufferLength, PropertyStart);
                    }
                }
                return props;
            }
        }

        public bool HasParsedProperties => props is not null;

        /// <summary>
        /// Ensures the full binary payload of the current export is loaded into <see cref="ExportEntry.Data"/>.
        /// Used by the few scanners that parse <see cref="LegendaryExplorerCore.Unreal.BinaryConverters.ObjectBinary"/>.
        /// </summary>
        public void EnsureFullExportLoaded()
        {
            if (_lazyPackage is not null && !export.IsDataLoaded())
            {
                _lazyPackage.LoadExport(export);
                HasFullExportData = true;
            }
        }

        /// <summary>
        /// Reads bytes from the current export starting at <paramref name="exportRelativeOffset"/> without
        /// forcing the full export binary to be allocated on the heap.
        /// </summary>
        public int ReadCurrentExportBytes(int exportRelativeOffset, Span<byte> destination)
        {
            if (export.IsDataLoaded())
            {
                ReadOnlySpan<byte> span = export.DataReadOnly;
                if (exportRelativeOffset < 0 || exportRelativeOffset >= span.Length)
                {
                    return 0;
                }
                int count = Math.Min(destination.Length, span.Length - exportRelativeOffset);
                span.Slice(exportRelativeOffset, count).CopyTo(destination);
                return count;
            }

            if (HasFullExportData)
            {
                if (exportRelativeOffset < 0 || exportRelativeOffset >= _exportBufferLength)
                {
                    return 0;
                }
                int count = Math.Min(destination.Length, _exportBufferLength - exportRelativeOffset);
                _exportBuffer.AsSpan(exportRelativeOffset, count).CopyTo(destination);
                return count;
            }

            return _lazyPackage.ReadExportBytes(export, exportRelativeOffset, destination);
        }

        /// <summary>
        /// Parses properties of another export in the same package (or returns cached properties if <paramref name="other"/>
        /// is the current export), without allocating full export data on lazy packages.
        /// </summary>
        public PropertyCollection GetOtherExportProperties(ExportEntry other)
        {
            if (other is null)
            {
                return null;
            }
            if (ReferenceEquals(other, export))
            {
                return Properties;
            }
            if (other.IsDataLoaded() || _lazyPackage is null || !ReferenceEquals(other.FileRef, export.FileRef))
            {
                return other.GetProperties();
            }

            int len = _lazyPackage.ReadExportPropertiesIntoBuffer(other, ref _auxBuffer, out int propStart, out _, out _);
            if (len < 0)
            {
                _lazyPackage.LoadExport(other);
                return other.GetProperties();
            }

            return other.GetPropertiesFromBuffer(_auxBuffer, 0, len, propStart);
        }

        public void Dispose()
        {
            FileLib?.Dispose();
            FileLib = null;
            if (_exportBuffer is not null)
            {
                ArrayPool<byte>.Shared.Return(_exportBuffer);
                _exportBuffer = null;
            }
            if (_auxBuffer is not null)
            {
                ArrayPool<byte>.Shared.Return(_auxBuffer);
                _auxBuffer = null;
            }
        }
    }

    /// <summary>
    /// Scans a single package file, adding all found records into a generated database
    /// </summary>
    public class SingleFileScanner
    {
        public string ShortFileName { get; }
        public volatile bool DumpCanceled;

        private static readonly MaterialScanner MaterialScannerInstance = new();
        private static readonly AnimationScanner AnimationScannerInstance = new();
        private static readonly MeshScanner MeshScannerInstance = new();
        private static readonly VFXScanner VFXScannerInstance = new();
        private static readonly TextureScanner TextureScannerInstance = new();
        private static readonly GUIScanner GUIScannerInstance = new();
        private static readonly ConversationScanner ConversationScannerInstance = new();
        private static readonly SequenceEventScanner SequenceEventScannerInstance = new();
        private static readonly TlkScanner TlkScannerInstance = new();
        private static readonly PlotUsageScanner PlotUsageScannerInstance = new();
        private static readonly ActorScanner ActorScannerInstance = new();
        private static readonly PropActionScanner PropActionScannerInstance = new();
        private static readonly BioMorphScanner BioMorphScannerInstance = new();
        private static readonly BioPlanetScanner BioPlanetScannerInstance = new();
        private static readonly FaceFXAssetScanner FaceFXAssetScannerInstance = new();

        // Kept for compatibility/reflection if inspected externally.
        private static readonly List<AssetScanner> Scanners =
        [
            new ClassScanner(),
            MaterialScannerInstance,
            AnimationScannerInstance,
            MeshScannerInstance,
            FaceFXAssetScannerInstance,
            VFXScannerInstance,
            TextureScannerInstance,
            GUIScannerInstance,
            ConversationScannerInstance,
            SequenceEventScannerInstance,
            TlkScannerInstance,
            PlotUsageScannerInstance,
            ActorScannerInstance,
            new GestureTrackScanner(),
            PropActionScannerInstance,
            BioMorphScannerInstance,
            BioPlanetScannerInstance
        ];

        [Flags]
        private enum ScannerMask : uint
        {
            None = 0,
            Material = 1 << 0,
            Animation = 1 << 1,
            Mesh = 1 << 2,
            VFX = 1 << 3,
            Texture = 1 << 4,
            GUI = 1 << 5,
            Conversation = 1 << 6,
            SequenceEvent = 1 << 7,
            PlotUsage = 1 << 8,
            Actor = 1 << 9,
            GestureTrack = 1 << 10,
            PropAction = 1 << 11,
            BioMorph = 1 << 12,
            BioPlanet = 1 << 13,
            TlkBinaryMap = 1 << 14,
            GestureConversationAux = 1 << 15,
            FaceFXAsset = 1 << 16
        }

        private sealed class ClassScanMeta
        {
            public readonly string ClassName;
            public readonly bool IsClass;
            public readonly bool IsComponent;
            public readonly bool HasDominantLightPreProp;
            public readonly bool IsMaterialInstance;
            public readonly ScannerMask Mask;
            public readonly PackageClassBatch.LocalClassEntry ClassBatchEntry;

            public ClassScanMeta(
                string className,
                bool isClass,
                bool isComponent,
                bool hasDominantLightPreProp,
                bool isMaterialInstance,
                ScannerMask mask,
                PackageClassBatch.LocalClassEntry classBatchEntry)
            {
                ClassName = className;
                IsClass = isClass;
                IsComponent = isComponent;
                HasDominantLightPreProp = hasDominantLightPreProp;
                IsMaterialInstance = isMaterialInstance;
                Mask = mask;
                ClassBatchEntry = classBatchEntry;
            }
        }

        private static readonly HashSet<string> PlotClasses =
        [
            "BioSeqAct_PMExecuteTransition", "BioSeqAct_PMExecuteConsequence", "BioSeqAct_PMCheckState",
            "BioSeqAct_PMCheckConditional", "BioSeqVar_StoryManagerInt",
            "BioSeqVar_StoryManagerFloat", "BioSeqVar_StoryManagerBool", "BioSeqVar_StoryManagerStateId",
            "SFXSceneShopNodePlotCheck", "BioWorldInfo", "BioStateEventMap", "BioCodexMap", "BioQuestMap", "BioConversation",
            "Function", "Bio2DANumberedRows"
        ];

        private readonly int _fileKey;
        private readonly string _file;
        private readonly AssetDBScanOptions _options;

        public SingleFileScanner(string file, int filekey, AssetDBScanOptions options)
        {
            ShortFileName = Path.GetFileNameWithoutExtension(file);
            _file = file;
            _fileKey = filekey;
            _options = options;
        }

        private static Lock syncObj = new();

        /// <summary>
        /// Dumps Property data to concurrent dictionary
        /// </summary>
        public bool DumpPackageFile(MEGame gameBeingDumped, ConcurrentAssetDB dbScanner)
        {
            if (DumpCanceled)
            {
                return false;
            }

            IMEPackage pcc = null;
            Stream ownedStream = null;
            string physicalOriginPath = _file;
            try
            {
                bool isCnd = _file.EndsWith(".cnd", StringComparison.OrdinalIgnoreCase);
                bool isBin = !isCnd && _file.EndsWith(".bin", StringComparison.OrdinalIgnoreCase);

                // Package localization depends only on the filename (see MEPackage constructor).
                // Skip non-matching localizations before opening or decompressing the file.
                if (!isCnd && !isBin)
                {
                    MELocalization fileLoc = _file.GetUnrealLocalization();
                    if (fileLoc != _options.Localization && fileLoc is not MELocalization.None)
                    {
                        return false;
                    }
                }

                // cnd files are not parsed from SFAR.
                // ME3 scene is pretty dead anyways...
                if (gameBeingDumped == MEGame.ME3 && !File.Exists(_file))
                {
                    // Might be in SFAR.
                    // We single thread the decompression of the file.
                    string me3Root = ME3Directory.DefaultGamePath;
                    if (string.IsNullOrEmpty(me3Root))
                    {
                        return false;
                    }
                    string testF = _file.TrimStart('/', '\\'); // Might start with /... that breaks path combine
                    DirectoryInfo parentDir = Directory.GetParent(Path.Combine(me3Root, testF));
                    if (parentDir is null)
                    {
                        return false;
                    }
                    string sfar = Path.Combine(parentDir.FullName, "Default.sfar");
                    if (File.Exists(sfar))
                    {
                        MemoryStream decompStream = null;
                        lock (syncObj)
                        {
                            DLCPackage dlp = dbScanner.SfarCache.GetOrAdd(sfar, static path => new DLCPackage(path));
                            var dlpFile = dlp.FindFileEntry(Path.GetFileName(_file));
                            if (dlpFile != -1)
                            {
                                // File found.
                                decompStream = dlp.DecompressEntry(dlpFile);
                            }
                        }

                        if (decompStream == null)
                        {
                            // File not on disk or in SFAR
                            // Not much we can do here...
                            return false;
                        }

                        ownedStream = decompStream;
                        physicalOriginPath = sfar;

                        // Cnd has special condition
                        if (isCnd)
                        {
                            new PlotUsageScanner().ScanCndFile(_file, _fileKey, dbScanner, _options, decompStream);
                            return true;
                        }

                        if (isBin)
                        {
                            bool isCoalescedBin = Path.GetFileName(_file).StartsWith("Coalesced", StringComparison.OrdinalIgnoreCase)
                                                  || CoalescedConverter.IsGame3Coalesced(decompStream);
                            if (isCoalescedBin)
                            {
                                new TlkScanner().ScanCoalescedFile(_file, _fileKey, dbScanner, decompStream);
                                return true;
                            }

                            return false;
                        }

                        // Package
                        pcc = MEPackageHandler.UnsafeLazyLoadForScan(decompStream, _file);
                    }
                    else
                    {
                        // File was not in SFAR either...
                        // Not much we can do here.
                        return false;
                    }
                }

                // @todo: ME3 SFAR fetch for this.
                if (isCnd)
                {
                    new PlotUsageScanner().ScanCndFile(_file, _fileKey, dbScanner, _options);
                    return true;
                }

                if (isBin)
                {
                    bool isCoalescedBin = Path.GetFileName(_file).StartsWith("Coalesced", StringComparison.OrdinalIgnoreCase)
                                          || CoalescedConverter.IsGame3Coalesced(_file);
                    if (isCoalescedBin)
                    {
                        new TlkScanner().ScanCoalescedFile(_file, _fileKey, dbScanner);
                        return true;
                    }

                    return false;
                }

                // Open from disk if we didn't before.
                if (pcc is null)
                {
                    var fs = new FileStream(_file, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 65536, FileOptions.SequentialScan);
                    ownedStream = fs;
                    pcc = MEPackageHandler.UnsafeLazyLoadForScan(fs, _file);
                }

                if (pcc.Game != gameBeingDumped)
                {
                    return false; //rogue file from other game or UDK
                }

                if (pcc.Localization != _options.Localization && pcc.Localization is not MELocalization.None)
                {
                    return false;
                }

                ILazyLoadPackage lazyPcc = PrepareLazyPackage(pcc, out bool hasGestureTracks, out bool hasBioConversations);

                (bool isDlc, bool isMod) = ClassifyPackageOrigin(pcc.Game, physicalOriginPath);

                var nameTable = new PackageNameTableInfo(pcc);
                var classBatch = new PackageClassBatch();
                var classMetaByIdx = new Dictionary<int, ClassScanMeta>(64);
                PackageGestureScanner gestureScanner = hasGestureTracks ? new PackageGestureScanner(pcc, hasBioConversations) : null;
                bool trackGestureAux = gestureScanner is { NeedsConversationLookup: true };
                int stackLength = GetStackLength(pcc);
                bool isGameME = pcc.Game.IsMEGame();

                using var tagScanner = new TagScanner(pcc, nameTable);
                ExportScanInfo esi = null;
                try
                {
                    foreach (ExportEntry export in pcc.Exports)
                    {
                        if (DumpCanceled)
                        {
                            return false;
                        }

                        ClassScanMeta meta = GetOrBuildClassMeta(export, pcc.Game, isGameME, trackGestureAux, classBatch, classMetaByIdx);
                        int precomputedPropStart = ComputeFastPropertyStart(export, meta, stackLength);

                        if (esi is null)
                        {
                            esi = new ExportScanInfo(export, _file, _fileKey, isMod, isDlc, lazyPcc, meta.ClassName, precomputedPropStart, meta.IsMaterialInstance);
                        }
                        else
                        {
                            esi.SetExport(export, meta.ClassName, precomputedPropStart, meta.IsMaterialInstance);
                        }

                        try
                        {
                            bool isInTagScope = tagScanner.IsExportInReferenceScope(export);

                            if (meta.IsClass)
                            {
                                ClassScanner.ScanClassDefinition(esi, dbScanner);
                                // Class exports have no properties and cannot contain string refs, tags, or scoped tag refs.
                                if ((meta.Mask & ScannerMask.PropAction) != 0)
                                {
                                    PropActionScannerInstance.ScanExport(esi, dbScanner, _options);
                                }
                                if (isInTagScope)
                                {
                                    tagScanner.ScanExportStructured(esi, dbScanner, true, false, 0, 0, false);
                                }
                                continue;
                            }

                            // Record ClassUsage locally (zero locks).
                            meta.ClassBatchEntry.Usages.Add(new ClassUsage(_fileKey, export.UIndex, esi.IsDefault, isMod));

                            // Single-pass walk over raw property bytes for ClassScanner + TlkScanner + TagScanner.
                            int refStart = tagScanner.ObjectRefBuffer.Count;
                            ExportPropertyWalkResult walk = StringRefPropertyProbe.WalkExportProperties(
                                export,
                                esi.DataReadOnly,
                                esi.PropertyStart,
                                nameTable,
                                meta.ClassBatchEntry.Properties,
                                isInTagScope,
                                tagScanner.ObjectRefBuffer);
                            int refEnd = tagScanner.ObjectRefBuffer.Count;

                            if (walk.PropsEnd >= 0)
                            {
                                esi.PropsEnd = walk.PropsEnd;
                            }
                            esi.HasTopLevelTagProperty = walk.HasTopLevelTagProperty;
                            esi.HasPrecomputedStringRefProbe = true;
                            esi.MayContainStringRefs = walk.MayContainStringRefs;

                            // Dispatch ONLY to specialized scanners that match this export's class.
                            ScannerMask mask = meta.Mask;
                            if (mask != ScannerMask.None)
                            {
                                if ((mask & ScannerMask.Material) != 0)
                                    MaterialScannerInstance.ScanExport(esi, dbScanner, _options);
                                if ((mask & ScannerMask.Animation) != 0)
                                    AnimationScannerInstance.ScanExport(esi, dbScanner, _options);
                                if ((mask & ScannerMask.Mesh) != 0)
                                    MeshScannerInstance.ScanExport(esi, dbScanner, _options);
                                if ((mask & ScannerMask.FaceFXAsset) != 0)
                                    FaceFXAssetScannerInstance.ScanExport(esi, dbScanner, _options);
                                if ((mask & ScannerMask.VFX) != 0)
                                    VFXScannerInstance.ScanExport(esi, dbScanner, _options);
                                if ((mask & ScannerMask.Texture) != 0)
                                    TextureScannerInstance.ScanExport(esi, dbScanner, _options);
                                if ((mask & ScannerMask.GUI) != 0)
                                    GUIScannerInstance.ScanExport(esi, dbScanner, _options);
                                if ((mask & ScannerMask.Conversation) != 0)
                                    ConversationScannerInstance.ScanExport(esi, dbScanner, _options);
                                if ((mask & ScannerMask.SequenceEvent) != 0)
                                    SequenceEventScannerInstance.ScanExport(esi, dbScanner, _options);
                                if ((mask & ScannerMask.PlotUsage) != 0)
                                    PlotUsageScannerInstance.ScanExport(esi, dbScanner, _options);
                                if ((mask & ScannerMask.Actor) != 0)
                                    ActorScannerInstance.ScanExport(esi, dbScanner, _options);
                                if ((mask & (ScannerMask.GestureTrack | ScannerMask.GestureConversationAux)) != 0)
                                    gestureScanner?.OnExport(esi, dbScanner);
                                if ((mask & ScannerMask.PropAction) != 0)
                                    PropActionScannerInstance.ScanExport(esi, dbScanner, _options);
                                if ((mask & ScannerMask.BioMorph) != 0)
                                    BioMorphScannerInstance.ScanExport(esi, dbScanner, _options);
                                if ((mask & ScannerMask.BioPlanet) != 0)
                                    BioPlanetScannerInstance.ScanExport(esi, dbScanner, _options);
                            }

                            if (!esi.IsDefault && (walk.MayContainStringRefs || (mask & ScannerMask.TlkBinaryMap) != 0))
                            {
                                TlkScannerInstance.ScanExport(esi, dbScanner, _options);
                            }

                            tagScanner.ScanExportStructured(
                                esi, dbScanner, isInTagScope,
                                walk.HasTagRefCandidate, refStart, refEnd, walk.TagNeedsFallback);
                        }
                        catch (Exception e) //when (!App.IsDebug)
                        {
                            System.Diagnostics.Debug.WriteLine($"Error while scanning {export.FileRef.FilePath} #{export.UIndex} {export.InstancedFullPath}: {e.FlattenException()}");
                        }
                    }

                    if (!DumpCanceled)
                    {
                        classBatch.FlushTo(pcc, dbScanner, isMod);
                        gestureScanner?.CompletePackageScan(pcc, esi, dbScanner);
                        tagScanner.CompletePackageScan(pcc, dbScanner, () => DumpCanceled);
                        return true;
                    }
                    return false;
                }
                finally
                {
                    esi?.Dispose();
                }
            }
            catch (Exception e) //when (!App.IsDebug)
            {
                throw new Exception($"Error dumping package file {_file}. See the inner exception for details.", e);
            }
            finally
            {
                // Lose package reference and release decompression / file stream immediately.
                pcc?.Dispose();
                ownedStream?.Dispose();
            }
        }

        internal static (bool IsDlc, bool IsMod) ClassifyPackageOrigin(MEGame game, string physicalFilePath, string gameRootOverride = null)
        {
            if (string.IsNullOrWhiteSpace(physicalFilePath))
            {
                return (false, true);
            }

            string normalizedPath;
            try
            {
                normalizedPath = Path.GetFullPath(physicalFilePath);
            }
            catch
            {
                normalizedPath = physicalFilePath.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
            }

            string root = string.IsNullOrWhiteSpace(gameRootOverride) ? MEDirectories.GetDefaultGamePath(game) : gameRootOverride;
            if (!string.IsNullOrWhiteSpace(root))
            {
                string dlcRoot = MEDirectories.GetDLCPath(game, root);
                if (!string.IsNullOrWhiteSpace(dlcRoot))
                {
                    foreach (string officialDlc in MEDirectories.OfficialDLC(game))
                    {
                        string officialPath = EnsureTrailingSeparator(Path.GetFullPath(Path.Combine(dlcRoot, officialDlc)));
                        if (normalizedPath.StartsWith(officialPath, StringComparison.OrdinalIgnoreCase))
                        {
                            return (true, false);
                        }
                    }

                    string normalizedDlcRoot = EnsureTrailingSeparator(Path.GetFullPath(dlcRoot));
                    if (normalizedPath.StartsWith(normalizedDlcRoot, StringComparison.OrdinalIgnoreCase))
                    {
                        return (false, true);
                    }
                }

                string cookedPath = MEDirectories.GetCookedPath(game, root);
                if (!string.IsNullOrWhiteSpace(cookedPath)
                    && normalizedPath.StartsWith(EnsureTrailingSeparator(Path.GetFullPath(cookedPath)), StringComparison.OrdinalIgnoreCase))
                {
                    return (false, false);
                }

                string bioGamePath = MEDirectories.GetBioGamePath(game, root);
                if (!string.IsNullOrWhiteSpace(bioGamePath)
                    && normalizedPath.StartsWith(EnsureTrailingSeparator(Path.GetFullPath(bioGamePath)), StringComparison.OrdinalIgnoreCase))
                {
                    return (false, false);
                }
            }

            return (false, true);
        }

        private static string EnsureTrailingSeparator(string path) =>
            path.EndsWith(Path.DirectorySeparatorChar) ? path : path + Path.DirectorySeparatorChar;

        private static ClassScanMeta GetOrBuildClassMeta(
            ExportEntry export,
            MEGame game,
            bool isGameME,
            bool trackGestureAux,
            PackageClassBatch classBatch,
            Dictionary<int, ClassScanMeta> cache)
        {
            int idxClass = export.idxClass;
            if (cache.TryGetValue(idxClass, out ClassScanMeta meta))
            {
                return meta;
            }

            bool isClass = idxClass == 0;
            string className = export.ClassName;
            string knownSuperClass = (export.Class as ExportEntry)?.SuperClassName;

            bool isComponent = !isClass && (GlobalUnrealObjectInfo.IsA(className, "Component", game, knownSuperClass: knownSuperClass)
                                            || (game == MEGame.UDK && className.EndsWith("Component")));
            bool hasDominantLightPreProp = isComponent
                                           && ((game >= MEGame.ME3 && className == "DominantDirectionalLightComponent")
                                               || className == "DominantSpotLightComponent");
            bool isMaterialInstance = !isClass && GlobalUnrealObjectInfo.IsA(className, "MaterialInstance", game, knownSuperClass: knownSuperClass);

            ScannerMask mask = ScannerMask.None;
            if (isClass)
            {
                mask |= ScannerMask.PropAction; // SFXWeapon_* class exports
            }
            else
            {
                if (className is "Material" or "DecalMaterial" || (isMaterialInstance && className != "BioMaterialInstanceConstant"))
                    mask |= ScannerMask.Material;
                if (className is "AnimSequence" or "SFXAmbPerfGameData")
                    mask |= ScannerMask.Animation;
                if (className is "SkeletalMesh" or "StaticMesh")
                    mask |= ScannerMask.Mesh;
                if (className == "FaceFXAsset")
                    mask |= ScannerMask.FaceFXAsset;
                if (className is "ParticleSystem" or "RvrClientEffect" or "BioVFXTemplate")
                    mask |= ScannerMask.VFX;
                if (className is "Texture2D" or "LightMapTexture2D" or "ShadowMapTexture2D" or "TerrainWeightMapTexture" or "TextureFlipBook" or "TextureCube" or "TextureMovie")
                    mask |= ScannerMask.Texture;
                if (className is "GFxMovieInfo" or "BioSWF")
                    mask |= ScannerMask.GUI;
                if (className is "BioConversation" or "BioSeqAct_StartConversation" or "SFXSeqAct_StartConversation" or "SFXSeqAct_StartAmbientConv")
                    mask |= ScannerMask.Conversation;
                if (className is "SeqAct_ActivateRemoteEvent" or "SeqAct_ConsoleCommand" or "SeqEvent_RemoteEvent" or "SeqEvent_Console")
                    mask |= ScannerMask.SequenceEvent;
                if (PlotClasses.Contains(className))
                    mask |= ScannerMask.PlotUsage;
                if (className is "SFXStuntActor" or "SFXPointOfInterest"
                    || className.StartsWith("SFXPawn", StringComparison.Ordinal)
                    || className.StartsWith("SFXSkeletalMeshActor", StringComparison.Ordinal))
                    mask |= ScannerMask.Actor;
                if (className == "BioEvtSysTrackGesture")
                    mask |= ScannerMask.GestureTrack;
                if (trackGestureAux && className is "BioConversation" or "Sequence" or "BioSeqEvt_ConvNode" or "SeqAct_Interp")
                    mask |= ScannerMask.GestureConversationAux;
                if (className is "BioGestureRuntimeData" or "BioEvtSysTrackProp")
                    mask |= ScannerMask.PropAction;
                if (isGameME && className == "BioMorphFace")
                    mask |= ScannerMask.BioMorph;
                if (className == "BioPlanet")
                    mask |= ScannerMask.BioPlanet;
                if (className is "BioCodexMap" or "BioQuestMap")
                    mask |= ScannerMask.TlkBinaryMap;
            }

            PackageClassBatch.LocalClassEntry batchEntry = isClass ? null : classBatch.CreateEntry(className);
            meta = new ClassScanMeta(className, isClass, isComponent, hasDominantLightPreProp, isMaterialInstance, mask, batchEntry);
            cache[idxClass] = meta;
            return meta;
        }

        private static int ComputeFastPropertyStart(ExportEntry export, ClassScanMeta meta, int stackLength)
        {
            if (meta.IsClass)
            {
                return 4;
            }
            if (export.HasStack)
            {
                return stackLength;
            }
            if (export.IsDefaultObject || !meta.IsComponent)
            {
                return 4;
            }
            if (meta.HasDominantLightPreProp)
            {
                // Needs first 4 bytes of export data to compute DominantLightShadowMap length.
                return -1;
            }

            int start = 8; // TemplateOwnerClass (4) + NetIndex (4)
            IEntry parent = export.Parent;
            while (parent is not null)
            {
                if (parent is ExportEntry { IsDefaultObject: true })
                {
                    start += 8; // TemplateName
                    break;
                }
                if (parent is ImportEntry && parent.ObjectName.Name.StartsWith("Default__"))
                {
                    start += 8; // TemplateName
                    break;
                }
                parent = parent.Parent;
            }
            return start;
        }

        private static int GetStackLength(IMEPackage pcc) =>
            pcc.Game switch
            {
                MEGame.UDK => 26,
                MEGame.ME3 or MEGame.LE1 or MEGame.LE2 or MEGame.LE3 or MEGame.LMP => 30,
                MEGame.ME1 or MEGame.ME2 when pcc.Platform == MEPackage.GamePlatform.PS3 => 30,
                _ => 32
            };

        /// <summary>
        /// Pre-loads only the rare exports that require full data across exports during a scan:
        /// non-native endian packages, BioAutoConditionals (decompiled via FileLib), ME1/LE1 local TLK exports
        /// in packages with conversations, and custom script definitions not already in GlobalUnrealObjectInfo.
        /// Also detects whether gesture tracks and conversations coexist in this package.
        /// </summary>
        private static ILazyLoadPackage PrepareLazyPackage(IMEPackage pcc, out bool hasGestureTracks, out bool hasBioConversations)
        {
            hasGestureTracks = false;
            hasBioConversations = false;

            bool isGame1 = pcc.Game.IsGame1();
            bool hasBioAutoConditionals = false;
            bool hasUnknownScriptDef = false;
            var knownClasses = GlobalUnrealObjectInfo.GetClasses(pcc.Game);
            var knownStructs = GlobalUnrealObjectInfo.GetStructs(pcc.Game);

            foreach (ExportEntry exp in pcc.Exports)
            {
                string cls = exp.ClassName;
                if (cls == "BioEvtSysTrackGesture")
                {
                    hasGestureTracks = true;
                }
                else if (cls == "BioConversation")
                {
                    hasBioConversations = true;
                }
                else if (cls == "Function" && exp.ParentName == "BioAutoConditionals")
                {
                    hasBioAutoConditionals = true;
                }
                else if (cls == "Class" && knownClasses is not null && !knownClasses.ContainsKey(exp.ObjectName.Name))
                {
                    hasUnknownScriptDef = true;
                }
                else if (cls == "ScriptStruct" && knownStructs is not null && !knownStructs.ContainsKey(exp.ObjectName.Name))
                {
                    hasUnknownScriptDef = true;
                }
            }

            if (pcc is not ILazyLoadPackage lazyPcc)
            {
                return null;
            }

            if (!pcc.Endian.IsNative)
            {
                foreach (ExportEntry exp in pcc.Exports)
                {
                    lazyPcc.LoadExport(exp);
                }
                return null;
            }

            if (hasBioAutoConditionals)
            {
                // FileLib reads Class/Function/Struct/Enum/Property/default exports across the package.
                foreach (ExportEntry exp in pcc.Exports)
                {
                    if (exp.IsScriptExport() || exp.IsDefaultObject)
                    {
                        lazyPcc.LoadExport(exp);
                    }
                }
            }
            else if (hasUnknownScriptDef)
            {
                // GlobalUnrealObjectInfo.generateClassInfo may read custom Class/ScriptStruct/Property exports.
                foreach (ExportEntry exp in pcc.Exports)
                {
                    if (exp.IsScriptExport())
                    {
                        lazyPcc.LoadExport(exp);
                    }
                }
            }

            if (isGame1 && hasBioConversations)
            {
                // ME1/LE1 LocalTalkFiles reads BioTlkFileSet and BioTlkFile binary data.
                foreach (ExportEntry exp in pcc.Exports)
                {
                    if (exp.ClassName is "BioTlkFileSet" or "BioTlkFile")
                    {
                        lazyPcc.LoadExport(exp);
                    }
                }
            }

            return lazyPcc;
        }
    }
}
