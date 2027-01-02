using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LegendaryExplorer.Dialogs;
using LegendaryExplorer.Misc;
using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorer.Tools.InterpEditor;
using LegendaryExplorer.Tools.LevelEditor.Scene3D;
using LegendaryExplorer.UserControls.SharedToolControls;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.ObjectInfo;

namespace LegendaryExplorer.UserControls.ExportLoaderControls;

public partial class GesturePreviewExportLoader : ExportLoaderControl
{
    public sealed class GesturePlaybackSettings
    {
        public float PlayRate { get; init; } = 1f;
        public float StartOffset { get; init; }
        public float EndOffset { get; init; }
        public float StartBlendDuration { get; init; }
        public float EndBlendDuration { get; init; }
        public float Weight { get; init; } = 1f;
        public float TransitionBlendTime { get; init; }
        public bool InvalidData { get; init; }
        public bool OneShotAnimation { get; init; }
        public bool ChainToPrevious { get; init; }
        public bool PlayUntilNext { get; init; }
        public bool TerminateAllGestures { get; init; }
        public bool UseDynamicAnimationSets { get; init; }
        public bool SnapToPose { get; init; }
        public string PoseFilter { get; init; }
        public string Pose { get; init; }
        public string GestureFilter { get; init; }
        public string Gesture { get; init; }
        public string ChainedGestures { get; init; }

        public string TimingText => $"Rate {PlayRate:F2}x | Cutoffs {StartOffset:F2}s / {EndOffset:F2}s | Blends {StartBlendDuration:F2}s / {EndBlendDuration:F2}s | Weight {Weight:F2} | Transition blend {TransitionBlendTime:F2}s";
        public string FlagsText => $"One-shot: {OneShotAnimation} | Chain previous: {ChainToPrevious} | Until next: {PlayUntilNext} | Terminate all: {TerminateAllGestures} | Snap: {SnapToPose} | Dynamic sets: {UseDynamicAnimationSets} | Invalid: {InvalidData}";
        public string FiltersText => $"Pose: {PoseFilter}/{Pose} | Gesture: {GestureFilter}/{Gesture} | Chained: {ChainedGestures}";
    }

    public sealed class GestureAnimationItem
    {
        public int? GestureIndex { get; init; }
        public float Time { get; init; }
        public float BlendDuration { get; init; }
        public int SlotOrder { get; init; }
        public string SlotName { get; init; }
        public NameReference SetName { get; init; }
        public NameReference AnimationName { get; init; }
        public ExportEntry AnimationExport { get; set; }
        public GesturePlaybackSettings Settings { get; init; }
        public bool IsControlMarker { get; init; }
        public float AnimationDuration => AnimationExport?.GetProperty<FloatProperty>("SequenceLength")?.Value ?? 0;
        public string DisplayName => GestureIndex is int index ? $"Gesture {index}: {SlotName}" : SlotName;
        public string TimelineText => GestureIndex is int ? $"Track time: {Time:F2}s" : "Track start";
        public string ReferenceText => IsControlMarker ? "Gesture control key" : $"{SetName.Instanced}.{AnimationName.Instanced}";
        public string ResolutionText => IsControlMarker
            ? "No animation; applies gesture-control flags"
            : AnimationExport == null ? "Animation not found in shared animation sets" : $"Export {AnimationExport.UIndex}";
        public string TimingText => Settings?.TimingText ?? $"Starting pose offset: {Time:F2}s";
        public string FlagsText => Settings?.FlagsText;
        public string FiltersText => Settings?.FiltersText;
    }

    private readonly record struct ResolvedMeshLocation(string FilePath, int UIndex, bool IsBaseGame);

    private sealed class SkeletonMeshCatalogEntry
    {
        public string MeshName { get; init; }
        public bool HasBaseGameUsage { get; init; }
        public IReadOnlyList<ResolvedMeshLocation> Locations { get; init; }
    }

    private sealed class SkeletonMeshCatalog
    {
        public IReadOnlyList<SkeletonMeshCatalogEntry> Entries { get; init; }
        public IReadOnlyDictionary<string, SkeletonMeshCatalogEntry> ByName { get; init; }
        public IReadOnlyList<MeshRecord> PickerRecords { get; init; }
    }

    private readonly record struct CatalogCacheKey(MEGame Game, string DbPath, DateTime LastWriteTimeUtc);

    // Process-wide lightweight skeleton mesh catalog so multiple GesturePreviewExportLoader instances
    // (Package Editor, Asset Database, Track Gestures, Favorites) share resolved paths without pinning
    // ~150 MB AssetDB objects per control.
    private static readonly ConcurrentDictionary<CatalogCacheKey, SkeletonMeshCatalog> SkeletonCatalogCache = new();

    private readonly PackageCache _packageCache = new();
    private readonly PackageCache _meshPackageCache = new();
    private readonly Dictionary<PreviewActorModelComponent, SkeletonMeshCatalogEntry> _selectedMeshes = [];
    private SkeletonMeshCatalog _catalog;
    private MEGame? _catalogGame;
    private MEGame? _loadedMeshGame;
    private MEGame? _catalogLoadInFlightGame;
    private bool _updatingPreviewModels;
    private bool _pendingTimelinePlay;
    private bool _timelineLoaded;
    private bool _disposed;
    private CancellationTokenSource _databaseLoadCancellationTokenSource;
    private List<GestureAnimationItem> _animations = [];
    private GestureAnimationItem _selectedAnimation;
    private string _statusText = "Load a preview mesh to play the gesture track.";
    private string _trackPropertiesText;

    public GestureAnimationItem SelectedAnimation
    {
        get => _selectedAnimation;
        set => SetProperty(ref _selectedAnimation, value);
    }

    public string TrackPropertiesText
    {
        get => _trackPropertiesText;
        private set => SetProperty(ref _trackPropertiesText, value);
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public GesturePreviewExportLoader() : base("Gesture Preview")
    {
        DataContext = this;
        InitializeComponent();
        AnimPreviewControl.AnimationCompleted += AnimPreviewControl_AnimationCompleted;
        AnimPreviewControl.AnimTimeChanged += AnimPreviewControl_AnimTimeChanged;
        AnimPreviewControl.SceneViewer.Loaded += SceneViewer_Loaded;
        AnimPreviewControl.SceneViewer.Unloaded += SceneViewer_Unloaded;
        AnimPreviewControl.SceneViewer.IsVisibleChanged += SceneViewer_IsVisibleChanged;
        AnimPreviewControl.SceneViewer.ResourcesCreated += SceneViewer_ResourcesCreated;
    }

    public override bool CanParse(ExportEntry exportEntry) =>
        exportEntry != null && !exportEntry.IsDefaultObject && exportEntry.IsA("BioEvtSysTrackGesture");

    public override void LoadExport(ExportEntry exportEntry)
    {
        if (_disposed)
        {
            return;
        }

        if (exportEntry == null)
        {
            UnloadExport();
            return;
        }

        bool gameChanged = _loadedMeshGame.HasValue && _loadedMeshGame != exportEntry.Game;

        // Release animation package cache from the previous track, while keeping loaded preview meshes
        // alive when switching between tracks of the same game so user-selected models and GPU buffers are reused.
        AnimPreviewControl.ClearAnimation();
        _packageCache.ReleasePackages();
        _timelineLoaded = false;

        if (gameChanged)
        {
            CancelCatalogLoad();
            _selectedMeshes.Clear();
            _loadedMeshGame = null;
            _catalog = null;
            _catalogGame = null;
            PreviewMeshTextBox.Clear();
            PreviewHeadMeshTextBox.Clear();
            PreviewHairMeshTextBox.Clear();
            AnimPreviewControl.Clear();
            _meshPackageCache.ReleasePackages();
        }

        CurrentLoadedExport = exportEntry;
        _animations = BuildAnimationTimeline(exportEntry, _packageCache);
        TrackPropertiesText = DescribeTrackProperties(exportEntry);
        AnimationListBox.ItemsSource = _animations;
        SelectedAnimation = _animations.FirstOrDefault();
        _pendingTimelinePlay = true;
        StatusText = _animations.Count == 0
            ? "This gesture track does not reference any animations."
            : $"Loaded {_animations.Count} animation slots in chronological order.";

        if (IsViewportReadyAndVisible())
        {
            _ = ActivatePreviewAsync();
        }
    }

    private bool IsViewportReady() =>
        !_disposed && AnimPreviewControl?.SceneViewer?.Context is { IsReady: true };

    private bool IsViewportReadyAndVisible() =>
        IsViewportReady() && AnimPreviewControl.SceneViewer.IsVisible;

    private string GetViewportErrorText() =>
        (AnimPreviewControl?.SceneViewer?.Context as MeshRenderContext)?.ErrorText;

    private void SceneViewer_ResourcesCreated(object sender, EventArgs e)
    {
        if (!_disposed && AnimPreviewControl.SceneViewer.IsVisible && CurrentLoadedExport != null)
        {
            _ = ActivatePreviewAsync();
        }
    }

    private void SceneViewer_Loaded(object sender, RoutedEventArgs e)
    {
        if (!_disposed && IsViewportReadyAndVisible() && CurrentLoadedExport != null)
        {
            _ = ActivatePreviewAsync();
        }
    }

    private void SceneViewer_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        if (e.NewValue is not true)
        {
            CancelCatalogLoad();
            AnimPreviewControl.Pause();
        }
        else if (IsViewportReadyAndVisible() && CurrentLoadedExport != null)
        {
            _ = ActivatePreviewAsync();
        }
    }

    private void SceneViewer_Unloaded(object sender, RoutedEventArgs e)
    {
        CancelCatalogLoad();
        AnimPreviewControl.Pause();
    }

    private async Task ActivatePreviewAsync()
    {
        ExportEntry export = CurrentLoadedExport;
        if (_disposed || export == null || !IsViewportReadyAndVisible())
        {
            return;
        }

        if (_loadedMeshGame == export.Game && AnimPreviewControl.CurrentMesh != null)
        {
            if (_pendingTimelinePlay || !_timelineLoaded)
            {
                PlayAllAnimations();
            }
            return;
        }

        if (_catalog != null && _catalogGame == export.Game)
        {
            ApplyOrResetPreviewModels(export.Game);
            return;
        }

        await LoadMeshCatalogAsync(export.Game);
    }

    internal static List<GestureAnimationItem> BuildAnimationTimeline(ExportEntry track, PackageCache packageCache,
        string raceCode = null)
    {
        var dynamicAnimSets = FindSharedDynamicAnimSets(track, packageCache);
        var result = new List<GestureAnimationItem>();
        AddStartingPose(track, dynamicAnimSets, result, packageCache, raceCode);

        var gestures = track.GetProperty<ArrayProperty<StructProperty>>("m_aGestures");
        var trackKeys = track.GetProperty<ArrayProperty<StructProperty>>("m_aTrackKeys");
        if (gestures == null)
        {
            return result;
        }

        for (int index = 0; index < gestures.Count; index++)
        {
            PropertyCollection properties = gestures[index].Properties;
            float time = trackKeys != null && index < trackKeys.Count
                ? trackKeys[index].Properties.GetProp<FloatProperty>("fTime")?.Value ?? 0
                : 0;
            float startBlendDuration = properties.GetProp<FloatProperty>("fStartBlendDuration")?.Value ?? 0;
            float endBlendDuration = properties.GetProp<FloatProperty>("fEndBlendDuration")?.Value ?? 0;
            GesturePlaybackSettings settings = ReadPlaybackSettings(properties, startBlendDuration, endBlendDuration);

            int animationCount = result.Count;
            AddAnimation(track.FileRef, result, index, time, 0, startBlendDuration, "Pose", properties, "nmPoseSet", "nmPoseAnim", settings, dynamicAnimSets, packageCache, raceCode);
            AddAnimation(track.FileRef, result, index, time, 1, startBlendDuration, "Gesture", properties, "nmGestureSet", "nmGestureAnim", settings, dynamicAnimSets, packageCache, raceCode);
            AddAnimation(track.FileRef, result, index, time, 2, endBlendDuration, "Transition", properties, "nmTransitionSet", "nmTransitionAnim", settings, dynamicAnimSets, packageCache, raceCode);
            if (result.Count == animationCount)
            {
                result.Add(new GestureAnimationItem
                {
                    GestureIndex = index,
                    Time = time,
                    SlotOrder = 3,
                    SlotName = "Control",
                    SetName = "None",
                    AnimationName = "None",
                    Settings = settings,
                    IsControlMarker = true,
                });
            }
        }

        return result.OrderBy(item => item.GestureIndex.HasValue)
            .ThenBy(item => item.Time)
            .ThenBy(item => item.GestureIndex)
            .ThenBy(item => item.SlotOrder)
            .ToList();
    }

    private static void AddStartingPose(ExportEntry track, IReadOnlyList<ExportEntry> dynamicAnimSets,
        ICollection<GestureAnimationItem> result, PackageCache packageCache, string raceCode)
    {
        PropertyCollection trackProperties = track.GetCondensedProperties();
        var setName = trackProperties.GetProp<NameProperty>("nmStartingPoseSet")?.Value ?? "None";
        var animationName = trackProperties.GetProp<NameProperty>("nmStartingPoseAnim")?.Value ?? "None";
        if (IsNone(animationName))
        {
            return;
        }

        var settings = new GesturePlaybackSettings
        {
            StartOffset = Math.Max(0, trackProperties.GetProp<FloatProperty>("m_fStartPoseOffset")?.Value ?? 0),
        };
        result.Add(CreateAnimationItem(track.FileRef, null, 0, -1, 0, "Starting Pose", setName, animationName, dynamicAnimSets, packageCache, raceCode, settings));
    }

    private static void AddAnimation(IMEPackage package, ICollection<GestureAnimationItem> result, int gestureIndex, float time, int slotOrder,
        float blendDuration, string slotName, PropertyCollection properties, string setPropertyName, string animationPropertyName,
        GesturePlaybackSettings settings, IReadOnlyList<ExportEntry> dynamicAnimSets, PackageCache packageCache, string raceCode)
    {
        var setName = properties.GetProp<NameProperty>(setPropertyName)?.Value ?? "None";
        var animationName = properties.GetProp<NameProperty>(animationPropertyName)?.Value ?? "None";
        if (!IsNone(animationName))
        {
            result.Add(CreateAnimationItem(package, gestureIndex, time, slotOrder, blendDuration, slotName, setName, animationName, dynamicAnimSets, packageCache, raceCode, settings));
        }
    }

    private static GestureAnimationItem CreateAnimationItem(IMEPackage package, int? gestureIndex, float time, int slotOrder, float blendDuration,
        string slotName, NameReference setName, NameReference animationName, IReadOnlyList<ExportEntry> dynamicAnimSets,
        PackageCache packageCache, string raceCode, GesturePlaybackSettings settings = null)
    {
        return new GestureAnimationItem
        {
            GestureIndex = gestureIndex,
            Time = time,
            BlendDuration = blendDuration,
            SlotOrder = slotOrder,
            SlotName = slotName,
            SetName = setName,
            AnimationName = animationName,
            AnimationExport = ResolveAnimation(package, setName, animationName, dynamicAnimSets, packageCache, raceCode),
            Settings = settings,
        };
    }

    private static float SanitizeNonNegative(float value) =>
        float.IsFinite(value) && value > 0f ? value : 0f;

    private static float SanitizePlayRate(float value) =>
        float.IsFinite(value) && value > 0.0001f ? value : 0.0001f;

    private static GesturePlaybackSettings ReadPlaybackSettings(PropertyCollection properties, float startBlendDuration, float endBlendDuration)
    {
        string EnumValue(string propertyName) => properties.GetProp<EnumProperty>(propertyName)?.Value.Instanced ?? "None";
        var chainedGestures = properties.GetProp<ArrayProperty<IntProperty>>("aChainedGestures");
        return new GesturePlaybackSettings
        {
            PlayRate = SanitizePlayRate(properties.GetProp<FloatProperty>("fPlayRate")?.Value ?? 1f),
            StartOffset = SanitizeNonNegative(properties.GetProp<FloatProperty>("fStartOffset")?.Value ?? 0),
            EndOffset = SanitizeNonNegative(properties.GetProp<FloatProperty>("fEndOffset")?.Value ?? 0),
            StartBlendDuration = SanitizeNonNegative(startBlendDuration),
            EndBlendDuration = SanitizeNonNegative(endBlendDuration),
            Weight = SanitizeNonNegative(properties.GetProp<FloatProperty>("fWeight")?.Value ?? 1f),
            TransitionBlendTime = SanitizeNonNegative(properties.GetProp<FloatProperty>("fTransBlendTime")?.Value ?? 0),
            InvalidData = properties.GetProp<BoolProperty>("bInvalidData")?.Value ?? false,
            OneShotAnimation = properties.GetProp<BoolProperty>("bOneShotAnim")?.Value ?? false,
            ChainToPrevious = properties.GetProp<BoolProperty>("bChainToPrevious")?.Value ?? false,
            PlayUntilNext = properties.GetProp<BoolProperty>("bPlayUntilNext")?.Value ?? false,
            TerminateAllGestures = properties.GetProp<BoolProperty>("bTerminateAllGestures")?.Value ?? false,
            UseDynamicAnimationSets = properties.GetProp<BoolProperty>("bUseDynAnimSets")?.Value ?? false,
            SnapToPose = properties.GetProp<BoolProperty>("bSnapToPose")?.Value ?? false,
            PoseFilter = EnumValue("ePoseFilter"),
            Pose = EnumValue("ePose"),
            GestureFilter = EnumValue("eGestureFilter"),
            Gesture = EnumValue("eGesture"),
            ChainedGestures = chainedGestures is { Count: > 0 }
                ? string.Join(", ", chainedGestures.Select(property => property.Value))
                : "None",
        };
    }

    private static string DescribeTrackProperties(ExportEntry track)
    {
        string startingPose = track.GetProperty<EnumProperty>("eStartingPose")?.Value.Instanced ?? "None";
        string poseFilter = track.GetProperty<EnumProperty>("ePoseFilter")?.Value.Instanced ?? "None";
        float startingPoseOffset = track.GetProperty<FloatProperty>("m_fStartPoseOffset")?.Value ?? 0;
        bool useDynamicSets = track.GetProperty<BoolProperty>("m_bUseDynamicAnimSets")?.Value ?? false;
        string actor = ActorTagLookup.FormatTag(track.GetProperty<NameProperty>("m_nmFindActor")?.Value.Instanced ?? "None", track.FileRef);
        string title = track.GetProperty<StrProperty>("TrackTitle")?.Value ?? track.ObjectName.Instanced;
        return $"{title} | Actor: {actor} | Starting pose: {startingPose} | Pose filter: {poseFilter} | Starting offset: {startingPoseOffset:F2}s | Dynamic sets: {useDynamicSets}";
    }

    private static ExportEntry ResolveAnimation(IMEPackage package, NameReference setName, NameReference animationName,
        IReadOnlyList<ExportEntry> dynamicAnimSets, PackageCache packageCache, string raceCode) =>
        DialoguePreviewTracks.ResolveGestureSequence(package, setName, animationName, raceCode, dynamicAnimSets, packageCache);

    internal static List<ExportEntry> FindSharedDynamicAnimSets(ExportEntry track, PackageCache packageCache)
    {
        IMEPackage package = track.FileRef;
        ExportEntry interpData = track.Parent is ExportEntry interpGroup && interpGroup.Parent is ExportEntry parentInterpData
            ? parentInterpData
            : null;
        ExportEntry sequence = interpData == null ? null : FindParentSequence(interpData);
        sequence ??= interpData?.Parent as ExportEntry;

        string propertyName = package.Game is MEGame.ME1 or MEGame.LE1 ? "m_aBioDynAnimSets" : "m_aSFXSharedAnimSets";
        var references = sequence?.GetProperty<ArrayProperty<ObjectProperty>>(propertyName);
        var dynamicAnimSets = new List<ExportEntry>();
        if (references != null)
        {
            foreach (ObjectProperty reference in references)
            {
                ExportEntry animSet = reference.ResolveToExport(package, packageCache);
                if (animSet?.ClassName == "BioDynamicAnimSet")
                {
                    dynamicAnimSets.Add(animSet);
                }
            }
        }

        if (dynamicAnimSets.Count == 0)
        {
            dynamicAnimSets.AddRange(package.Exports.Where(export => export.ClassName == "BioDynamicAnimSet"));
        }

        return dynamicAnimSets;
    }

    private static ExportEntry FindParentSequence(ExportEntry interpData)
    {
        foreach (ExportEntry export in interpData.FileRef.Exports)
        {
            if (export.ClassName is not ("SeqAct_Interp" or "BioSeqAct_PMCheckConditional"))
            {
                continue;
            }

            if (export.GetProperty<ObjectProperty>("InterpData")?.Value == interpData.UIndex)
            {
                return export.Parent as ExportEntry;
            }

            ArrayProperty<StructProperty> variableLinks = export
                .GetProperty<ArrayProperty<StructProperty>>("VariableLinks");
            bool linksInterpData = variableLinks?.Any(variableLink =>
                string.Equals(variableLink.GetProp<StrProperty>("LinkDesc")?.Value, "Data",
                    StringComparison.OrdinalIgnoreCase)
                && variableLink.GetProp<ArrayProperty<ObjectProperty>>("LinkedVariables")?
                    .Any(reference => reference.Value == interpData.UIndex) == true) == true;
            if (linksInterpData)
            {
                return export.Parent as ExportEntry;
            }
        }

        return null;
    }

    private static bool IsNone(NameReference name) =>
        string.IsNullOrWhiteSpace(name.Name) || name.Name.Equals("None", StringComparison.OrdinalIgnoreCase);

    private async Task LoadMeshCatalogAsync(MEGame game)
    {
        if (_databaseLoadCancellationTokenSource != null
            && !_databaseLoadCancellationTokenSource.IsCancellationRequested
            && _catalogLoadInFlightGame == game)
        {
            return;
        }

        CancelCatalogLoad();
        string databasePath = AssetDatabaseWindow.GetDBPath(game);
        if (!File.Exists(databasePath))
        {
            StatusText = $"No {game} Asset Database was found. Generate one to select a preview mesh.";
            return;
        }

        var cacheKey = new CatalogCacheKey(game, databasePath, File.GetLastWriteTimeUtc(databasePath));
        if (SkeletonCatalogCache.TryGetValue(cacheKey, out SkeletonMeshCatalog cachedCatalog))
        {
            _catalog = cachedCatalog;
            _catalogGame = game;
            ApplyOrResetPreviewModels(game);
            return;
        }

        var cts = new CancellationTokenSource();
        _databaseLoadCancellationTokenSource = cts;
        _catalogLoadInFlightGame = game;
        CancellationToken cancellationToken = cts.Token;

        try
        {
            SkeletonMeshCatalog catalog = await Task.Run(async () =>
            {
                var database = new AssetDB();
                await AssetDatabaseWindow.LoadDatabase(databasePath, game, database, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (database.DatabaseVersion != AssetDatabaseWindow.dbCurrentBuild)
                {
                    return null;
                }

                Dictionary<int, string> filePaths = await AssetDatabaseFilePathResolver.BuildIndexAsync(
                    database, game, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();

                return BuildLightweightCatalog(database, filePaths, cancellationToken);
            }, cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();
            if (_disposed || CurrentLoadedExport?.Game != game || !IsViewportReadyAndVisible())
            {
                return;
            }

            if (catalog == null)
            {
                StatusText = $"The {game} Asset Database is out of date. Regenerate it to select a preview mesh.";
                return;
            }

            SkeletonCatalogCache[cacheKey] = catalog;
            _catalog = catalog;
            _catalogGame = game;
            ApplyOrResetPreviewModels(game);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            if (!_disposed && CurrentLoadedExport?.Game == game)
            {
                StatusText = $"Could not load preview meshes: {exception.Message}";
            }
        }
        finally
        {
            if (ReferenceEquals(_databaseLoadCancellationTokenSource, cts))
            {
                _databaseLoadCancellationTokenSource = null;
                _catalogLoadInFlightGame = null;
                cts.Dispose();
            }
        }
    }

    private static SkeletonMeshCatalog BuildLightweightCatalog(
        AssetDB database,
        Dictionary<int, string> filePaths,
        CancellationToken cancellationToken)
    {
        var entries = new List<SkeletonMeshCatalogEntry>();
        var byName = new Dictionary<string, SkeletonMeshCatalogEntry>(StringComparer.OrdinalIgnoreCase);
        var pickerRecords = new List<MeshRecord>();

        foreach (MeshRecord mesh in database.Meshes
                     .Where(m => m.IsSkeleton && !PreviewActorModelDefaults.IsNone(m))
                     .OrderBy(m => m.MeshName, StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var locations = new List<ResolvedMeshLocation>();
            bool hasBaseGame = false;
            foreach (MeshUsage usage in PreviewActorModelDefaults.GetUsages(mesh, database, baseGameOnly: false))
            {
                if (usage.FileKey < 0 || usage.FileKey >= database.FileList.Count)
                {
                    continue;
                }

                if (filePaths.TryGetValue(usage.FileKey, out string filePath) && File.Exists(filePath))
                {
                    bool isBaseGame = PreviewActorModelDefaults.IsBaseGameUsage(database, usage);
                    hasBaseGame |= isBaseGame;
                    locations.Add(new ResolvedMeshLocation(filePath, usage.UIndex, isBaseGame));
                }
            }

            if (locations.Count == 0)
            {
                continue;
            }

            var entry = new SkeletonMeshCatalogEntry
            {
                MeshName = mesh.MeshName,
                HasBaseGameUsage = hasBaseGame,
                Locations = locations,
            };
            if (byName.TryAdd(entry.MeshName, entry))
            {
                entries.Add(entry);
                pickerRecords.Add(new MeshRecord(entry.MeshName, true, false, 0));
            }
        }

        return new SkeletonMeshCatalog
        {
            Entries = entries,
            ByName = byName,
            PickerRecords = pickerRecords,
        };
    }

    private static SkeletonMeshCatalogEntry FindDefaultCatalogMesh(
        SkeletonMeshCatalog catalog, PreviewActorModelComponent component, MEGame game)
    {
        if (catalog == null)
        {
            return null;
        }

        string preferredName = PreviewActorModelDefaults.GetMeshName(component);
        if (catalog.ByName.TryGetValue(preferredName, out SkeletonMeshCatalogEntry preferred))
        {
            return preferred;
        }

        if (component is PreviewActorModelComponent.Body)
        {
            string fallbackName = game switch
            {
                MEGame.LE1 or MEGame.ME1 => "QRN_FAC_ARM_LGTa_MDL",
                MEGame.LE2 or MEGame.ME2 => "QRN_TLI_LGTa_MDL",
                _ => "QRN_ARM_TLIa_MDL"
            };
            if (catalog.ByName.TryGetValue(fallbackName, out SkeletonMeshCatalogEntry fallback))
            {
                return fallback;
            }
        }

        return null;
    }

    private void PreviewMeshSelect_Click(object sender, RoutedEventArgs e)
    {
        if (_disposed || _updatingPreviewModels || _catalog == null
            || sender is not Button { Tag: string componentName }
            || !Enum.TryParse(componentName, out PreviewActorModelComponent component))
        {
            return;
        }
        string current = GetPreviewMeshTextBox(component).Text;
        StringSelectorMeshSource ResolveCatalogMeshPreview(string meshName)
        {
            if (string.IsNullOrEmpty(meshName)
                || string.Equals(meshName, PreviewActorModelDefaults.NoneMeshName, StringComparison.OrdinalIgnoreCase)
                || !_catalog.ByName.TryGetValue(meshName, out SkeletonMeshCatalogEntry catalogEntry))
            {
                return null;
            }

            foreach (ResolvedMeshLocation loc in catalogEntry.Locations)
            {
                if (!string.IsNullOrEmpty(loc.FilePath) && File.Exists(loc.FilePath))
                {
                    return new StringSelectorMeshSource(FilePath: loc.FilePath, UIndex: loc.UIndex);
                }
            }

            return null;
        }

        MeshRecord selected = PreviewActorModelDefaults.SelectMesh(this, _catalog.PickerRecords, component, current,
            ResolveCatalogMeshPreview);
        if (selected is null) return;

        if (PreviewActorModelDefaults.IsNone(selected))
        {
            _selectedMeshes.Remove(component);
            GetPreviewMeshTextBox(component).Text = PreviewActorModelDefaults.NoneMeshName;
            AnimPreviewControl.ClearSkeletalMesh(component);
            return;
        }

        if (_catalog.ByName.TryGetValue(selected.MeshName, out SkeletonMeshCatalogEntry entry))
        {
            if (LoadPreviewMesh(entry, component, baseGameOnly: false))
            {
                _selectedMeshes[component] = entry;
                GetPreviewMeshTextBox(component).Text = entry.MeshName;
                if (component is PreviewActorModelComponent.Body)
                {
                    _loadedMeshGame = CurrentLoadedExport?.Game;
                    PlayAllAnimations();
                }
            }
        }
    }

    private void ResetPreviewModels_Click(object sender, RoutedEventArgs e)
    {
        if (!_disposed && CurrentLoadedExport is not null)
        {
            _selectedMeshes.Clear();
            _loadedMeshGame = null;
            _meshPackageCache.ReleasePackages();
            if (_catalog != null && _catalogGame == CurrentLoadedExport.Game)
            {
                ResetPreviewModels(CurrentLoadedExport.Game);
            }
            else if (IsViewportReadyAndVisible())
            {
                _ = LoadMeshCatalogAsync(CurrentLoadedExport.Game);
            }
        }
    }

    private void ApplyOrResetPreviewModels(MEGame game)
    {
        if (!IsViewportReadyAndVisible() || _catalog == null)
        {
            return;
        }

        if (_selectedMeshes.TryGetValue(PreviewActorModelComponent.Body, out SkeletonMeshCatalogEntry existingBody)
            && existingBody != null)
        {
            _updatingPreviewModels = true;
            try
            {
                foreach (PreviewActorModelComponent component in Enum.GetValues<PreviewActorModelComponent>())
                {
                    if (_selectedMeshes.TryGetValue(component, out SkeletonMeshCatalogEntry entry) && entry != null)
                    {
                        if (LoadPreviewMesh(entry, component, baseGameOnly: false))
                        {
                            GetPreviewMeshTextBox(component).Text = entry.MeshName;
                        }
                    }
                    else
                    {
                        GetPreviewMeshTextBox(component).Text = PreviewActorModelDefaults.NoneMeshName;
                        AnimPreviewControl.ClearSkeletalMesh(component);
                    }
                }
            }
            finally
            {
                _updatingPreviewModels = false;
            }

            _loadedMeshGame = AnimPreviewControl.CurrentMesh != null ? game : null;
            if (AnimPreviewControl.CurrentMesh != null)
            {
                PlayAllAnimations();
            }
            return;
        }

        ResetPreviewModels(game);
    }

    private void ResetPreviewModels(MEGame game)
    {
        if (!IsViewportReadyAndVisible() || _catalog == null)
        {
            return;
        }

        _updatingPreviewModels = true;
        try
        {
            // Load Body, Head, and Hair first; start timeline playback once after all components are bound.
            foreach (PreviewActorModelComponent component in Enum.GetValues<PreviewActorModelComponent>())
            {
                SkeletonMeshCatalogEntry entry = FindDefaultCatalogMesh(_catalog, component, game);
                GetPreviewMeshTextBox(component).Text = entry?.MeshName ?? PreviewActorModelDefaults.NoneMeshName;
                if (entry is not null && LoadPreviewMesh(entry, component, baseGameOnly: false))
                {
                    _selectedMeshes[component] = entry;
                }
                else
                {
                    _selectedMeshes.Remove(component);
                    AnimPreviewControl.ClearSkeletalMesh(component);
                }
            }
        }
        finally
        {
            _updatingPreviewModels = false;
        }

        _loadedMeshGame = AnimPreviewControl.CurrentMesh != null ? game : null;
        if (AnimPreviewControl.CurrentMesh != null)
        {
            PlayAllAnimations();
        }
    }

    private TextBox GetPreviewMeshTextBox(PreviewActorModelComponent component) => component switch
    {
        PreviewActorModelComponent.Body => PreviewMeshTextBox,
        PreviewActorModelComponent.Head => PreviewHeadMeshTextBox,
        PreviewActorModelComponent.Hair => PreviewHairMeshTextBox,
        _ => throw new ArgumentOutOfRangeException(nameof(component))
    };

    private bool LoadPreviewMesh(SkeletonMeshCatalogEntry mesh, PreviewActorModelComponent component, bool baseGameOnly)
    {
        if (mesh == null || !IsViewportReady())
        {
            return false;
        }

        IEnumerable<ResolvedMeshLocation> locations = baseGameOnly
            ? mesh.Locations.Where(loc => loc.IsBaseGame)
            : mesh.Locations;

        foreach (ResolvedMeshLocation loc in locations)
        {
            if (string.IsNullOrEmpty(loc.FilePath) || !File.Exists(loc.FilePath))
            {
                continue;
            }

            try
            {
                // Keep mesh packages cached while the preview uses them so co-located Body/Head/Hair
                // open the PCC once and In-Game Shaders never read from a disposed package.
                IMEPackage meshPackage = _meshPackageCache.GetCachedPackage(loc.FilePath, true);
                if (meshPackage != null && meshPackage.TryGetUExport(loc.UIndex, out ExportEntry meshExport)
                    && meshExport.ClassName == "SkeletalMesh")
                {
                    AnimPreviewControl.LoadSkeletalMesh(component, meshExport);
                    string expectedErrorPrefix = component == PreviewActorModelComponent.Body
                        ? "Error loading mesh:"
                        : $"Error loading {component.ToString().ToLowerInvariant()} mesh:";
                    string viewportError = GetViewportErrorText();
                    if ((component == PreviewActorModelComponent.Body && AnimPreviewControl.CurrentMesh == null)
                        || (!string.IsNullOrEmpty(viewportError) && viewportError.StartsWith(expectedErrorPrefix, StringComparison.Ordinal)))
                    {
                        StatusText = viewportError ?? $"Could not load mesh '{mesh.MeshName}'.";
                        return false;
                    }
                    return true;
                }
            }
            catch (Exception exception)
            {
                System.Diagnostics.Debug.WriteLine($"Could not load gesture preview mesh '{mesh.MeshName}' from '{loc.FilePath}': {exception.Message}");
            }
        }

        StatusText = $"Could not resolve mesh '{mesh.MeshName}' to an installed package.";
        return false;
    }

    private void PlayAll_Click(object sender, RoutedEventArgs e)
    {
        PlayAllAnimations();
    }

    private void PlayAllAnimations()
    {
        if (_disposed || AnimPreviewControl.CurrentMesh == null)
        {
            return;
        }

        _pendingTimelinePlay = false;
        int resolvedCount = 0;
        GestureAnimationItem firstResolved = null;
        for (int i = 0; i < _animations.Count; i++)
        {
            if (_animations[i].AnimationExport != null)
            {
                firstResolved ??= _animations[i];
                resolvedCount++;
            }
        }

        if (resolvedCount == 0)
        {
            _timelineLoaded = false;
            AnimPreviewControl.ClearAnimation();
            StatusText = "No animations in this gesture track could be resolved.";
            return;
        }

        List<AnimationPreviewControl.AnimationTimelineClip> timeline = BuildPlaybackTimeline(_animations);
        if (timeline.Count == 0)
        {
            _timelineLoaded = false;
            AnimPreviewControl.ClearAnimation();
            StatusText = "This gesture track has no valid animation time ranges to play.";
            return;
        }

        SelectedAnimation = firstResolved;
        AnimationListBox.SelectedItem = SelectedAnimation;
        AnimPreviewControl.LoadAnimSequenceTimeline(timeline);
        if (!string.IsNullOrEmpty(GetViewportErrorText()))
        {
            _timelineLoaded = false;
            StatusText = GetViewportErrorText();
            return;
        }

        _timelineLoaded = true;
        AnimPreviewControl.Play();
        StatusText = $"Playing {resolvedCount} resolved animations as one blended gesture timeline.";
    }

    private void AnimPreviewControl_AnimationCompleted()
    {
        StatusText = "Finished playing the gesture track.";
    }

    private void AnimPreviewControl_AnimTimeChanged(float time)
    {
        // _animations is already ordered by (GestureIndex.HasValue, Time, GestureIndex, SlotOrder).
        // Scan without LINQ allocations on every render tick.
        GestureAnimationItem activeItem = null;
        float bestTime = float.NegativeInfinity;
        int bestSlotOrder = int.MaxValue;
        for (int i = 0; i < _animations.Count; i++)
        {
            GestureAnimationItem item = _animations[i];
            if (!item.GestureIndex.HasValue || item.Time > time)
            {
                continue;
            }

            if (item.Time > bestTime || (item.Time == bestTime && item.SlotOrder < bestSlotOrder))
            {
                bestTime = item.Time;
                bestSlotOrder = item.SlotOrder;
                activeItem = item;
            }
        }

        activeItem ??= _animations.Count > 0 ? _animations[0] : null;
        if (activeItem != null && activeItem != SelectedAnimation)
        {
            SelectedAnimation = activeItem;
            AnimationListBox.SelectedItem = activeItem;
            AnimationListBox.ScrollIntoView(activeItem);
        }
    }

    private void AnimationListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_disposed || AnimPreviewControl.CurrentMesh == null
            || AnimationListBox.SelectedItem is not GestureAnimationItem item
            || item.AnimationExport == null)
        {
            return;
        }

        if (!_timelineLoaded)
        {
            List<AnimationPreviewControl.AnimationTimelineClip> timeline = BuildPlaybackTimeline(_animations);
            if (timeline.Count == 0)
            {
                return;
            }

            AnimPreviewControl.LoadAnimSequenceTimeline(timeline);
            if (!string.IsNullOrEmpty(GetViewportErrorText()))
            {
                return;
            }
            _timelineLoaded = true;
        }

        double clampedTime = Math.Clamp(item.Time, AnimPreviewControl.AnimSliderMin, AnimPreviewControl.AnimSliderMax);
        AnimPreviewControl.AnimSliderValue = clampedTime;
        SelectedAnimation = item;
        StatusText = $"Moved to {item.DisplayName} at {clampedTime:F2}s.";
    }

    internal static List<AnimationPreviewControl.AnimationTimelineClip> BuildPlaybackTimeline(
        List<GestureAnimationItem> animations) => BuildPlaybackTimelineWithBaseLayer(animations,
        hasExternalBaseLayer: false);

    internal static List<AnimationPreviewControl.AnimationTimelineClip> BuildPlaybackTimelineWithBaseLayer(
        List<GestureAnimationItem> animations, bool hasExternalBaseLayer, float? playbackDuration = null)
    {
        var timeline = new List<AnimationPreviewControl.AnimationTimelineClip>();
        List<IGrouping<int?, GestureAnimationItem>> gestureGroups = animations
            .Where(item => item.GestureIndex.HasValue && item.Settings is { InvalidData: false })
            .GroupBy(item => item.GestureIndex)
            .OrderBy(group => group.First().Time)
            .ToList();

        for (int groupIndex = 0; groupIndex < gestureGroups.Count; groupIndex++)
        {
            IGrouping<int?, GestureAnimationItem> group = gestureGroups[groupIndex];
            List<GestureAnimationItem> items = group.OrderBy(item => item.SlotOrder).ToList();
            GesturePlaybackSettings settings = items[0].Settings;
            float keyTime = items[0].Time;
            IGrouping<int?, GestureAnimationItem> nextTimeGroup = gestureGroups
                .Skip(groupIndex + 1)
                .FirstOrDefault(nextGroup => nextGroup.First().Time > keyTime);
            float? nextKeyTime = nextTimeGroup?.First().Time;
            float? terminationTime = gestureGroups
                .Skip(groupIndex + 1)
                .FirstOrDefault(nextGroup => nextGroup.Any(item => item.Settings.TerminateAllGestures))?
                .First().Time;
            float? chainTime = nextTimeGroup?.Any(item => item.Settings.ChainToPrevious) == true
                ? nextKeyTime
                : null;
            float? cutoffTime = terminationTime is null
                ? chainTime
                : chainTime is null ? terminationTime : Math.Min(terminationTime.Value, chainTime.Value);

            GestureAnimationItem pose = items.FirstOrDefault(item => item.SlotName == "Pose" && item.AnimationExport is not null);
            GestureAnimationItem gesture = items.FirstOrDefault(item => item.SlotName == "Gesture" && item.AnimationExport is not null);
            GestureAnimationItem transition = items.FirstOrDefault(item => item.SlotName == "Transition" && item.AnimationExport is not null);
            float? transitionStart = null;
            float? transitionEnd = null;
            float transitionBlendIn = 0;
            float transitionBlendOut = 0;
            if (transition != null)
            {
                transitionBlendOut = settings.TransitionBlendTime > 0
                    ? settings.TransitionBlendTime
                    : settings.EndBlendDuration;
                transitionBlendIn = settings.SnapToPose ? 0 : settings.StartBlendDuration;
                transitionStart = keyTime;
                transitionEnd = transitionStart.Value + GetPlaybackDuration(transition, settings);
                if (cutoffTime is float transitionCutoff)
                {
                    transitionEnd = Math.Min(transitionEnd.Value, transitionCutoff);
                }
            }

            float primaryDuration = GetPlaybackDuration(gesture ?? pose, settings);
            float primaryEnd = keyTime + primaryDuration;
            if (cutoffTime is float cutoff)
            {
                primaryEnd = Math.Min(primaryEnd, cutoff);
            }
            if (settings.PlayUntilNext && nextKeyTime is float next)
            {
                primaryEnd = next;
            }

            // A Pose + Transition key describes an entry into the Pose. The destination pose must
            // not start advancing underneath the transition at keyTime: doing that reveals it more
            // than four seconds into its loop when WI_WallLeanLeftEnter fades out. Start the pose at
            // the transition's fade-out so its first frame receives the authored handoff instead.
            float poseStart = transitionEnd is float resolvedTransitionEnd
                ? Math.Max(keyTime, resolvedTransitionEnd - transitionBlendOut)
                : keyTime;
            float naturalPoseEnd = poseStart + GetPlaybackDuration(pose, settings);
            float poseEnd = naturalPoseEnd;
            // A BioGestureData Pose is the base stance for subsequent overlay gestures, not a
            // one-shot clip. Keep it evaluated until the node ends unless another authored pose
            // or a terminate-all key replaces it. Otherwise a short idle sequence expires and the
            // skeletal player falls back to the standing bind pose before the dialogue node ends.
            float? nextPoseTime = gestureGroups
                .Skip(groupIndex + 1)
                .FirstOrDefault(nextGroup => nextGroup.First().Time > keyTime
                                             && nextGroup.Any(item => item.SlotName == "Pose"
                                                                      && item.AnimationExport is not null))?
                .First().Time;
            float? poseBoundary = playbackDuration is > 0 && playbackDuration.Value > keyTime
                ? playbackDuration
                : null;
            if (nextPoseTime is float nextPose)
            {
                poseBoundary = poseBoundary is float boundary ? Math.Min(boundary, nextPose) : nextPose;
            }
            if (terminationTime is float poseTermination)
            {
                poseBoundary = poseBoundary is float boundary
                    ? Math.Min(boundary, poseTermination)
                    : poseTermination;
            }
            if (poseBoundary is float resolvedPoseEnd)
            {
                poseEnd = resolvedPoseEnd;
            }
            bool loopPose = !settings.OneShotAnimation
                            && (settings.PlayUntilNext
                                || poseEnd > naturalPoseEnd + 0.0001f);
            // The node switch replaces this complete gesture track. Blending its pose out at the
            // node boundary only reveals nmStartingPoseAnim underneath (E22 uses a standing idle),
            // even though the next node continues the authored wall-lean pose.
            bool poseEndsAtNodeBoundary = playbackDuration is float nodeEnd
                                          && Math.Abs(poseEnd - nodeEnd) < 0.0001f;
            float poseBlendOut = poseEndsAtNodeBoundary ? 0 : settings.EndBlendDuration;

            float poseBlendIn = transitionEnd.HasValue ? 0 : settings.SnapToPose ? 0 : settings.StartBlendDuration;
            AddTimelineClip(timeline, pose, poseStart, poseEnd, settings, poseBlendIn,
                poseBlendOut, loopPose);
            AddTimelineClip(timeline, gesture, keyTime, primaryEnd, settings, settings.SnapToPose ? 0 : settings.StartBlendDuration,
                settings.EndBlendDuration, settings.PlayUntilNext && !settings.OneShotAnimation);

            if (transition != null && transitionStart.HasValue && transitionEnd.HasValue)
            {
                // A transition leads from the prior base pose into the newly authored Pose. It
                // therefore needs to relinquish the body gradually at its end. Fading it only at
                // the start and then dropping it at transitionEnd caused E22's wall-lean enter to
                // hard-cut back to WI_WallLeanLeftIdle near the node boundary.
                AddTimelineClip(timeline, transition, transitionStart.Value, transitionEnd.Value, settings,
                    transitionBlendIn, transitionBlendOut, false,
                    useMotionBoneMask: false);
            }
        }

        GestureAnimationItem startingPose = animations.FirstOrDefault(item => !item.GestureIndex.HasValue);
        if (startingPose != null && timeline.Count == 0)
        {
            float startingPoseDuration = Math.Max(0.001f, GetPlaybackDuration(startingPose, startingPose.Settings));
            AddTimelineClip(timeline, startingPose, 0, startingPoseDuration, startingPose.Settings, 0, 0, true, insertAtStart: true);
        }
        else if (startingPose != null)
        {
            float timelineStart = timeline.Min(clip => clip.StartTime);
            float timelineEnd = timeline.Max(clip => clip.EndTime);
            AddTimelineClip(timeline, startingPose, timelineStart, timelineEnd, startingPose.Settings, 0, 0, true, insertAtStart: true);
        }

        return timeline;
    }

    private static float GetPlaybackDuration(GestureAnimationItem item, GesturePlaybackSettings settings)
    {
        if (item == null)
        {
            return 0;
        }

        float sourceDuration = Math.Max(0, item.AnimationDuration - settings.StartOffset - settings.EndOffset);
        return sourceDuration / Math.Max(0.0001f, settings.PlayRate);
    }

    private static void AddTimelineClip(IList<AnimationPreviewControl.AnimationTimelineClip> timeline, GestureAnimationItem item,
        float startTime, float endTime, GesturePlaybackSettings settings, float blendIn, float blendOut, bool loop,
        bool insertAtStart = false, bool useMotionBoneMask = false)
    {
        if (item?.AnimationExport == null || endTime <= startTime)
        {
            return;
        }

        float animationStart = Math.Min(settings.StartOffset, item.AnimationDuration);
        float animationEnd = Math.Max(animationStart, item.AnimationDuration - settings.EndOffset);
        if (animationEnd <= animationStart)
        {
            return;
        }

        var clip = new AnimationPreviewControl.AnimationTimelineClip
        {
            AnimationExport = item.AnimationExport,
            StartTime = startTime,
            EndTime = endTime,
            AnimationStartTime = animationStart,
            AnimationEndTime = animationEnd,
            PlayRate = settings.PlayRate,
            BlendInDuration = blendIn,
            BlendOutDuration = blendOut,
            Weight = settings.Weight,
            Loop = loop,
            IsBaseLayer = item.SlotName is "Starting Pose" or "Pose",
            IsTransition = item.SlotName == "Transition",
            UseMotionBoneMask = useMotionBoneMask && item.SlotName is "Gesture" or "Transition",
        };
        if (insertAtStart)
        {
            timeline.Insert(0, clip);
        }
        else
        {
            timeline.Add(clip);
        }
    }

    private void CancelCatalogLoad()
    {
        _databaseLoadCancellationTokenSource?.Cancel();
        _databaseLoadCancellationTokenSource?.Dispose();
        _databaseLoadCancellationTokenSource = null;
        _catalogLoadInFlightGame = null;
    }

    public override void UnloadExport()
    {
        CancelCatalogLoad();
        _animations = [];
        _pendingTimelinePlay = false;
        _timelineLoaded = false;
        _loadedMeshGame = null;
        AnimationListBox.ItemsSource = null;
        PreviewMeshTextBox.Clear();
        PreviewHeadMeshTextBox.Clear();
        PreviewHairMeshTextBox.Clear();
        SelectedAnimation = null;
        TrackPropertiesText = null;
        StatusText = "Load a preview mesh to play the gesture track.";
        AnimPreviewControl.Clear();
        _packageCache.ReleasePackages();
        _meshPackageCache.ReleasePackages();
        CurrentLoadedExport = null;
    }

    public override void FocusPreview() => AnimPreviewControl.FocusPreview();

    public override void PopOut()
    {
        if (CurrentLoadedExport == null)
        {
            return;
        }

        var window = new ExportLoaderHostedWindow(new GesturePreviewExportLoader(), CurrentLoadedExport)
        {
            Title = $"{CurrentLoadedExport.UIndex} {CurrentLoadedExport.InstancedFullPath}",
        };
        window.Show();
    }

    public override void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;

        CancelCatalogLoad();
        _catalog = null;
        _catalogGame = null;
        _loadedMeshGame = null;
        _selectedMeshes.Clear();
        AnimPreviewControl.AnimationCompleted -= AnimPreviewControl_AnimationCompleted;
        AnimPreviewControl.AnimTimeChanged -= AnimPreviewControl_AnimTimeChanged;
        AnimPreviewControl.SceneViewer.Loaded -= SceneViewer_Loaded;
        AnimPreviewControl.SceneViewer.Unloaded -= SceneViewer_Unloaded;
        AnimPreviewControl.SceneViewer.IsVisibleChanged -= SceneViewer_IsVisibleChanged;
        AnimPreviewControl.SceneViewer.ResourcesCreated -= SceneViewer_ResourcesCreated;
        AnimPreviewControl.Dispose();
        _packageCache.Dispose();
        _meshPackageCache.Dispose();
        CurrentLoadedExport = null;
    }
}
