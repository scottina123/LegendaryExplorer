using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using LegendaryExplorer.Dialogs;
using LegendaryExplorer.Misc;
using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorer.Tools.LevelEditor.Scene3D;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.ObjectInfo;
using Microsoft.Win32;
using MessageBox = LegendaryExplorer.SharedUI.ThemedMessageBox;

namespace LegendaryExplorer.UserControls.ExportLoaderControls;

/// <summary>
/// Live 3D animation preview export loader for <c>AnimSequence</c> and <c>SFXAmbPerfGameData</c> exports
/// in Package Editor. Plays animations directly from the live in-memory package without relying on a built
/// Asset Database scan.
/// </summary>
public partial class AnimationPreviewExportLoader : ExportLoaderControl
{
    private const string BrowsePackageOption = "Browse package file...";
    private const string CurrentPackagePrefix = "[Current Package] ";

    private sealed record PreviewMeshSource(
        string MeshName,
        string FilePath,
        int UIndex,
        bool IsFromCurrentPackage = false,
        bool IsNone = false);

    private static readonly ConcurrentDictionary<MEGame, Dictionary<PreviewActorModelComponent, PreviewMeshSource>>
        DefaultGameMeshCache = new();

    private static readonly (string FileBaseName, string[] MeshNames)[] DefaultBodyCandidates =
    [
        ("BioH_Miranda_00", [PreviewActorModelDefaults.BodyMeshName]),
        ("BioH_Exp3_Miranda_0", [PreviewActorModelDefaults.BodyMeshName]),
        ("BioD_Cat003_500Miranda", [PreviewActorModelDefaults.BodyMeshName]),
        ("BioD_CitHub_Dock_Miranda", [PreviewActorModelDefaults.BodyMeshName]),
        ("BIOG_HMF_ARM_MIR_R", [PreviewActorModelDefaults.BodyMeshName]),
        ("BIOG_HMF_ARM_CTH_R", ["HMF_ARM_CTHb_MDL", "HMF_ARM_CTHa_MDL"]),
        ("BIOG_HMF_ARM_LGT_R", ["HMF_ARM_LGTa_MDL", "HMF_ARM_LGTb_MDL"]),
        ("BIOG_HMF_ARM_NKD_R", ["HMF_ARM_NKDa_MDL", "HMF_ARM_NKDc_MDL"]),
        ("BIOG_HMF_ARM_SHP_R", ["HMF_ARM_SHPa_MDL"]),
        ("BIOG_HMM_ARM_CTH_R", ["HMM_ARM_CTHa_MDL", "HMM_ARM_CTHb_MDL"]),
        ("EntryMenu", ["HMF_ARM_LGTb_MDL", "HMF_ARM_MEDb_MDL"]),
        ("BIOG_QRN_FAC_ARM_LGT_R", ["QRN_FAC_ARM_LGTa_MDL"]),
        ("BIOG_QRN_ARM_TLI_R", ["QRN_ARM_TLIa_MDL"]),
    ];

    private static readonly (string FileBaseName, string[] MeshNames)[] DefaultMirandaHeadCandidates =
    [
        ("BioH_Miranda_00", [PreviewActorModelDefaults.HeadMeshName]),
        ("BioH_Exp3_Miranda_0", [PreviewActorModelDefaults.HeadMeshName]),
        ("BioD_Cat003_500Miranda", [PreviewActorModelDefaults.HeadMeshName]),
        ("BioD_CitHub_Dock_Miranda", [PreviewActorModelDefaults.HeadMeshName]),
        ("BIOG_HMF_HED_PROMiranda_R", [PreviewActorModelDefaults.HeadMeshName]),
    ];

    private static readonly (string FileBaseName, string[] MeshNames)[] DefaultFallbackHeadCandidates =
    [
        ("BIOG_HMF_HED_PROShepard_R", ["HMF_HED_PROShepard_MDL"]),
        ("BIOG_HMF_HED_PROCustom_R", ["HMF_HED_PROCustom_MDL"]),
        ("EntryMenu", ["HMF_HED_PROShepard_MDL", "HMF_HED_PROCustom_MDL"]),
    ];

    private static readonly (string FileBaseName, string[] MeshNames)[] DefaultMirandaHairCandidates =
    [
        ("BioH_Miranda_00", [PreviewActorModelDefaults.HairMeshName]),
        ("BioH_Exp3_Miranda_0", [PreviewActorModelDefaults.HairMeshName]),
        ("BioD_Cat003_500Miranda", [PreviewActorModelDefaults.HairMeshName]),
        ("BioD_CitHub_Dock_Miranda", [PreviewActorModelDefaults.HairMeshName]),
        ("BIOG_HMF_HIR_PROMiranda_R", [PreviewActorModelDefaults.HairMeshName]),
    ];

    private static readonly string[] PackageExtensions = [".pcc", ".upk", ".sfm"];

    private readonly PackageCache _ambPerfPackageCache = new();
    private readonly Dictionary<PreviewActorModelComponent, PreviewMeshSource> _selectedMeshSources = [];

    private MEGame? _loadedMeshGame;
    private MEGame? _selectedMeshGame;
    private bool _pendingAnimationLoad;
    private bool _isViewportVisible;
    private bool _disposed;
    private CancellationTokenSource _meshLoadCts;

    // Optional AssetDB mesh list for the Select... picker (never required for playback or defaults)
    private AssetDB _optionalMeshDatabase;
    private Dictionary<int, string> _optionalDatabaseFilePaths = [];
    private List<MeshRecord> _optionalDatabaseMeshes = [];
    private Task _optionalDatabaseLoadTask;
    private MEGame? _optionalDatabaseGame;
    private CancellationTokenSource _optionalDatabaseCts;

    // SFXAmbPerfGameData playback state
    private List<AmbPerfStep> _ambPerfAnimQueue;
    private int _ambPerfAnimIndex;
    private int _ambPerfVersion;

    private string _statusText = "Open the Animations tab to preview this animation.";
    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public AnimationPreviewExportLoader() : base("Animation Preview")
    {
        DataContext = this;
        InitializeComponent();
        AnimPreviewControl.SceneViewer.Loaded += SceneViewer_Loaded;
        AnimPreviewControl.SceneViewer.Unloaded += SceneViewer_Unloaded;
        AnimPreviewControl.SceneViewer.ResourcesCreated += SceneViewer_ResourcesCreated;
    }

    public override bool CanParse(ExportEntry exportEntry) =>
        exportEntry != null
        && !exportEntry.IsDefaultObject
        && (exportEntry.ClassName is "AnimSequence" or "SFXAmbPerfGameData"
            || exportEntry.IsA("AnimSequence")
            || exportEntry.IsA("SFXAmbPerfGameData"));

    public override void LoadExport(ExportEntry exportEntry)
    {
        if (exportEntry == null)
        {
            UnloadExport();
            return;
        }

        StopAmbPerfPlayback();
        _ambPerfPackageCache.ReleasePackages();

        bool gameChanged = _loadedMeshGame.HasValue && _loadedMeshGame != exportEntry.Game;
        bool packageChanged = CurrentLoadedExport != null && !ReferenceEquals(CurrentLoadedExport.FileRef, exportEntry.FileRef);

        if (gameChanged)
        {
            _selectedMeshSources.Clear();
            _selectedMeshGame = null;
            _loadedMeshGame = null;
            ClearMeshTextBoxes();
            AnimPreviewControl.Clear();
        }
        else if (packageChanged)
        {
            ClearCurrentPackageMeshSources();
        }

        CurrentLoadedExport = exportEntry;
        _pendingAnimationLoad = true;
        StatusText = $"Ready to preview {exportEntry.ObjectName.Instanced}.";

        if (IsViewportReadyAndVisible())
        {
            _ = ActivatePreviewAsync();
        }
    }

    public override void UnloadExport()
    {
        CancelMeshLoad();
        StopAmbPerfPlayback();
        _ambPerfPackageCache.ReleasePackages();
        ClearCurrentPackageMeshSources();
        _pendingAnimationLoad = false;
        _loadedMeshGame = null;
        CurrentLoadedExport = null;
        AnimPreviewControl.Clear();
        StatusText = "Select an AnimSequence or SFXAmbPerfGameData to preview.";
    }

    public override void FocusPreview() => AnimPreviewControl.FocusPreview();

    public override void PopOut()
    {
        if (CurrentLoadedExport == null)
        {
            return;
        }

        var window = new ExportLoaderHostedWindow(new AnimationPreviewExportLoader(), CurrentLoadedExport)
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

        CancelMeshLoad();
        CancelOptionalDatabaseLoad();
        StopAmbPerfPlayback();

        AnimPreviewControl.SceneViewer.Loaded -= SceneViewer_Loaded;
        AnimPreviewControl.SceneViewer.Unloaded -= SceneViewer_Unloaded;
        AnimPreviewControl.SceneViewer.ResourcesCreated -= SceneViewer_ResourcesCreated;
        AnimPreviewControl.Dispose();
        _ambPerfPackageCache.Dispose();

        _optionalMeshDatabase = null;
        _optionalDatabaseFilePaths.Clear();
        _optionalDatabaseMeshes = [];
        _selectedMeshSources.Clear();
        CurrentLoadedExport = null;
    }

    #region Viewport Lifecycle

    private bool IsViewportReady() =>
        !_disposed && AnimPreviewControl?.SceneViewer?.Context is { IsReady: true };

    private bool IsViewportReadyAndVisible() =>
        IsViewportReady() && AnimPreviewControl.SceneViewer.IsVisible;

    private void SceneViewer_ResourcesCreated(object sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        _isViewportVisible = AnimPreviewControl.SceneViewer.IsVisible;
        if (_isViewportVisible && CurrentLoadedExport != null)
        {
            _ = ActivatePreviewAsync();
        }
    }

    private void SceneViewer_Loaded(object sender, RoutedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        _isViewportVisible = AnimPreviewControl.SceneViewer.IsVisible;
        if (IsViewportReadyAndVisible() && CurrentLoadedExport != null)
        {
            _ = ActivatePreviewAsync();
        }
    }

    private void SceneViewer_Unloaded(object sender, RoutedEventArgs e)
    {
        _isViewportVisible = false;
        CancelMeshLoad();
        AnimPreviewControl.Pause();
        AnimPreviewControl.AnimationCompleted -= OnAmbPerfStepCompleted;
        _ambPerfVersion++;
    }

    private async Task ActivatePreviewAsync()
    {
        ExportEntry export = CurrentLoadedExport;
        if (_disposed || export == null || !IsViewportReadyAndVisible())
        {
            return;
        }

        EnsureOptionalDatabaseLoading(export.Game);

        if (_loadedMeshGame == export.Game && AnimPreviewControl.CurrentMesh != null)
        {
            if (_pendingAnimationLoad)
            {
                PlayCurrentExport();
            }
            else
            {
                ResumeCurrentPlayback();
            }
            return;
        }

        await EnsurePreviewModelsLoadedAsync(export);
    }

    #endregion

    #region Preview Model Loading (No AssetDB Required)

    private async Task EnsurePreviewModelsLoadedAsync(ExportEntry export, bool forceResetDefaults = false)
    {
        CancelMeshLoad();
        var cts = new CancellationTokenSource();
        _meshLoadCts = cts;
        CancellationToken ct = cts.Token;

        MEGame game = export.Game;

        try
        {
            Dictionary<PreviewActorModelComponent, PreviewMeshSource> sources;
            if (!forceResetDefaults
                && _selectedMeshGame == game
                && _selectedMeshSources.TryGetValue(PreviewActorModelComponent.Body, out PreviewMeshSource existingBody)
                && !existingBody.IsNone)
            {
                sources = new Dictionary<PreviewActorModelComponent, PreviewMeshSource>(_selectedMeshSources);
            }
            else
            {
                StatusText = $"Loading default {game} preview model...";
                sources = await Task.Run(() => ResolveDefaultMeshSources(game, ct), ct);
                ct.ThrowIfCancellationRequested();

                if (_disposed || !ReferenceEquals(CurrentLoadedExport, export) || !IsViewportReadyAndVisible())
                {
                    return;
                }

                // Fallback to any SkeletalMesh inside the currently open package if no game files were found
                if (!sources.TryGetValue(PreviewActorModelComponent.Body, out PreviewMeshSource bodySource) || bodySource.IsNone)
                {
                    PreviewMeshSource localMesh = FindLocalPackageFallbackMesh(export);
                    if (localMesh != null)
                    {
                        sources[PreviewActorModelComponent.Body] = localMesh;
                    }
                }

                _selectedMeshSources.Clear();
                foreach ((PreviewActorModelComponent comp, PreviewMeshSource src) in sources)
                {
                    _selectedMeshSources[comp] = src;
                }
                _selectedMeshGame = game;
            }

            if (_disposed || !ReferenceEquals(CurrentLoadedExport, export) || !IsViewportReadyAndVisible())
            {
                return;
            }

            ApplyPreviewMeshSources(sources, export.FileRef);
            _loadedMeshGame = AnimPreviewControl.CurrentMesh != null ? game : null;

            if (AnimPreviewControl.CurrentMesh != null)
            {
                PlayCurrentExport();
            }
            else
            {
                StatusText = $"No default preview skeletal mesh was found for {game}. Click 'Select...' next to Body to choose a SkeletalMesh.";
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!_disposed && ReferenceEquals(CurrentLoadedExport, export))
            {
                StatusText = $"Could not load preview model: {ex.Message}";
            }
        }
    }

    private static Dictionary<PreviewActorModelComponent, PreviewMeshSource> ResolveDefaultMeshSources(
        MEGame game, CancellationToken ct)
    {
        if (DefaultGameMeshCache.TryGetValue(game, out Dictionary<PreviewActorModelComponent, PreviewMeshSource> cached))
        {
            return new Dictionary<PreviewActorModelComponent, PreviewMeshSource>(cached);
        }

        var result = new Dictionary<PreviewActorModelComponent, PreviewMeshSource>();
        CaseInsensitiveDictionary<string> gameFiles = null;
        try
        {
            gameFiles = MELoadedFiles.GetFilesLoadedInGame(game, forceUseCached: true);
        }
        catch
        {
            // Game directory may not be configured; fall through to empty result.
        }

        if (gameFiles is { Count: > 0 })
        {
            PreviewMeshSource body = FindFirstMeshInGameFiles(gameFiles, DefaultBodyCandidates, ct);
            if (body != null)
            {
                result[PreviewActorModelComponent.Body] = body;

                bool isMirandaBody = string.Equals(body.MeshName, PreviewActorModelDefaults.BodyMeshName,
                    StringComparison.OrdinalIgnoreCase);

                if (isMirandaBody)
                {
                    // Prefer Head and Hair from the exact same Miranda package first
                    PreviewMeshSource head = FindMeshInPackageFile(body.FilePath, [PreviewActorModelDefaults.HeadMeshName])
                                             ?? FindFirstMeshInGameFiles(gameFiles, DefaultMirandaHeadCandidates, ct);
                    if (head != null)
                    {
                        result[PreviewActorModelComponent.Head] = head;
                    }

                    PreviewMeshSource hair = FindMeshInPackageFile(body.FilePath, [PreviewActorModelDefaults.HairMeshName])
                                             ?? FindFirstMeshInGameFiles(gameFiles, DefaultMirandaHairCandidates, ct);
                    if (hair != null)
                    {
                        result[PreviewActorModelComponent.Hair] = hair;
                    }
                }
                else
                {
                    PreviewMeshSource head = FindFirstMeshInGameFiles(gameFiles, DefaultFallbackHeadCandidates, ct);
                    if (head != null)
                    {
                        result[PreviewActorModelComponent.Head] = head;
                    }
                }
            }
        }

        if (result.Count > 0)
        {
            DefaultGameMeshCache[game] = new Dictionary<PreviewActorModelComponent, PreviewMeshSource>(result);
        }

        return result;
    }

    private static PreviewMeshSource FindFirstMeshInGameFiles(
        CaseInsensitiveDictionary<string> gameFiles,
        (string FileBaseName, string[] MeshNames)[] candidates,
        CancellationToken ct)
    {
        foreach ((string fileBaseName, string[] meshNames) in candidates)
        {
            ct.ThrowIfCancellationRequested();
            foreach (string ext in PackageExtensions)
            {
                if (!gameFiles.TryGetValue(fileBaseName + ext, out string filePath) || !File.Exists(filePath))
                {
                    continue;
                }

                PreviewMeshSource found = FindMeshInPackageFile(filePath, meshNames);
                if (found != null)
                {
                    return found;
                }
            }
        }

        return null;
    }

    private static PreviewMeshSource FindMeshInPackageFile(string filePath, string[] meshNames)
    {
        if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
        {
            return null;
        }

        try
        {
            using IMEPackage pkg = MEPackageHandler.OpenMEPackage(filePath);
            foreach (string meshName in meshNames)
            {
                ExportEntry export = pkg.Exports.FirstOrDefault(e =>
                    !e.IsDefaultObject
                    && e.ClassName == "SkeletalMesh"
                    && string.Equals(e.ObjectName.Instanced, meshName, StringComparison.OrdinalIgnoreCase));
                if (export != null)
                {
                    return new PreviewMeshSource(export.ObjectName.Instanced, filePath, export.UIndex);
                }
            }
        }
        catch
        {
            // Ignore unreadable packages and try the next candidate.
        }

        return null;
    }

    private static PreviewMeshSource FindLocalPackageFallbackMesh(ExportEntry currentExport)
    {
        IMEPackage pkg = currentExport?.FileRef;
        if (pkg == null)
        {
            return null;
        }

        ExportEntry skelMesh = pkg.Exports.FirstOrDefault(e => !e.IsDefaultObject && e.ClassName == "SkeletalMesh");
        return skelMesh == null
            ? null
            : new PreviewMeshSource(skelMesh.ObjectName.Instanced, null, skelMesh.UIndex, IsFromCurrentPackage: true);
    }

    private void ApplyPreviewMeshSources(
        IReadOnlyDictionary<PreviewActorModelComponent, PreviewMeshSource> sources,
        IMEPackage currentPackage)
    {
        // Load Body first so additional meshes (Head/Hair) bind against the Body RefSkeleton.
        foreach (PreviewActorModelComponent component in Enum.GetValues<PreviewActorModelComponent>())
        {
            if (sources.TryGetValue(component, out PreviewMeshSource source) && source != null && !source.IsNone)
            {
                LoadPreviewMeshSource(component, source, currentPackage, replayAfterBodyLoad: false);
            }
            else
            {
                GetPreviewMeshTextBox(component).Text = PreviewActorModelDefaults.NoneMeshName;
                AnimPreviewControl.ClearSkeletalMesh(component);
            }
        }
    }

    private bool LoadPreviewMeshSource(
        PreviewActorModelComponent component,
        PreviewMeshSource source,
        IMEPackage currentPackage,
        bool replayAfterBodyLoad)
    {
        if (source == null || source.IsNone)
        {
            GetPreviewMeshTextBox(component).Text = PreviewActorModelDefaults.NoneMeshName;
            AnimPreviewControl.ClearSkeletalMesh(component);
            return true;
        }

        try
        {
            if (source.IsFromCurrentPackage)
            {
                if (currentPackage != null && currentPackage.TryGetUExport(source.UIndex, out ExportEntry localExport)
                    && localExport.ClassName == "SkeletalMesh")
                {
                    AnimPreviewControl.LoadSkeletalMesh(component, localExport);
                    GetPreviewMeshTextBox(component).Text = source.MeshName;
                    if (component == PreviewActorModelComponent.Body)
                    {
                        _loadedMeshGame = currentPackage.Game;
                        if (replayAfterBodyLoad && CurrentLoadedExport != null)
                        {
                            PlayCurrentExport();
                        }
                    }
                    return true;
                }

                StatusText = $"Could not find local mesh '{source.MeshName}' in the current package.";
                return false;
            }

            if (string.IsNullOrEmpty(source.FilePath) || !File.Exists(source.FilePath))
            {
                StatusText = $"Could not locate package for mesh '{source.MeshName}'.";
                return false;
            }

            using IMEPackage meshPackage = MEPackageHandler.OpenMEPackage(source.FilePath);
            if (!meshPackage.TryGetUExport(source.UIndex, out ExportEntry meshExport))
            {
                StatusText = $"Could not resolve mesh '{source.MeshName}' in '{Path.GetFileName(source.FilePath)}'.";
                return false;
            }

            AnimPreviewControl.LoadSkeletalMesh(component, meshExport);
            GetPreviewMeshTextBox(component).Text = source.MeshName;
            if (component == PreviewActorModelComponent.Body)
            {
                _loadedMeshGame = CurrentLoadedExport?.Game ?? meshPackage.Game;
                if (replayAfterBodyLoad && CurrentLoadedExport != null)
                {
                    PlayCurrentExport();
                }
            }
            return true;
        }
        catch (Exception ex)
        {
            StatusText = $"Could not load mesh '{source.MeshName}': {ex.Message}";
            return false;
        }
    }

    #endregion

    #region Live Animation & SFXAmbPerfGameData Playback

    private void PlayCurrentExport()
    {
        ExportEntry export = CurrentLoadedExport;
        if (_disposed || export == null || AnimPreviewControl.CurrentMesh == null)
        {
            return;
        }

        _pendingAnimationLoad = false;
        StopAmbPerfPlayback();
        _ambPerfPackageCache.ReleasePackages();

        if (export.ClassName == "SFXAmbPerfGameData" || export.IsA("SFXAmbPerfGameData"))
        {
            PlayAmbPerfExport(export);
        }
        else
        {
            PlayAnimSequenceExport(export);
        }
    }

    private void PlayAnimSequenceExport(ExportEntry animExport)
    {
        AnimPreviewControl.LoadAnimSequence(animExport);

        string viewportError = GetViewportErrorText();
        if (!string.IsNullOrEmpty(viewportError))
        {
            StatusText = $"{viewportError} Use Body -> Select... to choose a compatible SkeletalMesh.";
            return;
        }

        AnimPreviewControl.Play();

        string seqName = animExport.GetProperty<NameProperty>("SequenceName")?.Value.Instanced
                         ?? animExport.ObjectName.Instanced;
        int numFrames = animExport.GetProperty<IntProperty>("NumFrames")?.Value ?? 0;
        float length = animExport.GetProperty<FloatProperty>("SequenceLength")?.Value ?? 0f;
        StatusText = numFrames > 0
            ? $"Playing AnimSequence: {seqName} ({numFrames} frames, {length:F2}s)"
            : $"Playing AnimSequence: {seqName}";
    }

    private void PlayAmbPerfExport(ExportEntry ambPerfExport)
    {
        _ambPerfAnimQueue = AmbPerfSequenceHelper.BuildStepSequence(ambPerfExport, _ambPerfPackageCache);
        _ambPerfAnimIndex = 0;

        if (_ambPerfAnimQueue.Count == 0)
        {
            AnimPreviewControl.ClearAnimation();
            StatusText = $"No AnimSequences could be resolved from {ambPerfExport.ObjectName.Instanced}.";
            return;
        }

        AmbPerfStep firstStep = _ambPerfAnimQueue[0];
        if (_ambPerfAnimQueue.Count == 1)
        {
            AnimPreviewControl.LoadAnimSequence(firstStep.AnimExport);
        }
        else
        {
            AnimPreviewControl.LoadAnimSequenceNonLooping(firstStep.AnimExport);
        }

        string viewportError = GetViewportErrorText();
        if (!string.IsNullOrEmpty(viewportError))
        {
            StatusText = $"{viewportError} Use Body -> Select... to choose a compatible SkeletalMesh.";
            return;
        }

        AnimPreviewControl.Play();
        if (_ambPerfAnimQueue.Count > 1)
        {
            AnimPreviewControl.AnimationCompleted += OnAmbPerfStepCompleted;
        }

        UpdateAmbPerfStatusText();
    }

    private void ResumeCurrentPlayback()
    {
        if (CurrentLoadedExport == null || AnimPreviewControl.CurrentMesh == null)
        {
            return;
        }

        if (_ambPerfAnimQueue is { Count: > 1 })
        {
            AnimPreviewControl.AnimationCompleted -= OnAmbPerfStepCompleted;
            AnimPreviewControl.AnimationCompleted += OnAmbPerfStepCompleted;
        }

        AnimPreviewControl.Play();
    }

    private void OnAmbPerfStepCompleted()
    {
        if (_disposed || !_isViewportVisible || _ambPerfAnimQueue == null || _ambPerfAnimQueue.Count <= 1)
        {
            return;
        }

        // Unsubscribe immediately to prevent re-entry from render-thread or Play() callbacks.
        AnimPreviewControl.AnimationCompleted -= OnAmbPerfStepCompleted;

        _ambPerfAnimIndex = (_ambPerfAnimIndex + 1) % _ambPerfAnimQueue.Count;
        int expectedVersion = _ambPerfVersion;

        _ = Dispatcher.InvokeAsync(() =>
        {
            if (_disposed || !_isViewportVisible || _ambPerfVersion != expectedVersion
                || _ambPerfAnimQueue == null || _ambPerfAnimIndex >= _ambPerfAnimQueue.Count)
            {
                return;
            }

            AmbPerfStep step = _ambPerfAnimQueue[_ambPerfAnimIndex];
            if (step.BlendInTime > 0f)
            {
                AnimPreviewControl.CrossfadeToAnimSequence(step.AnimExport, step.BlendInTime);
            }
            else
            {
                AnimPreviewControl.LoadAnimSequenceNonLooping(step.AnimExport);
                AnimPreviewControl.Play();
            }

            UpdateAmbPerfStatusText();
            AnimPreviewControl.AnimationCompleted += OnAmbPerfStepCompleted;
        });
    }

    private void UpdateAmbPerfStatusText()
    {
        if (CurrentLoadedExport == null || _ambPerfAnimQueue == null || _ambPerfAnimIndex >= _ambPerfAnimQueue.Count)
        {
            return;
        }

        ExportEntry stepExport = _ambPerfAnimQueue[_ambPerfAnimIndex].AnimExport;
        string stepName = stepExport.GetProperty<NameProperty>("SequenceName")?.Value.Instanced
                          ?? stepExport.ObjectName.Instanced;
        StatusText = _ambPerfAnimQueue.Count == 1
            ? $"Playing Ambient Performance: {CurrentLoadedExport.ObjectName.Instanced} ({stepName})"
            : $"Playing Ambient Performance: {CurrentLoadedExport.ObjectName.Instanced} — step {_ambPerfAnimIndex + 1}/{_ambPerfAnimQueue.Count}: {stepName}";
    }

    private void StopAmbPerfPlayback()
    {
        AnimPreviewControl.AnimationCompleted -= OnAmbPerfStepCompleted;
        _ambPerfVersion++;
        _ambPerfAnimQueue = null;
        _ambPerfAnimIndex = 0;
    }

    private string GetViewportErrorText() =>
        (AnimPreviewControl?.SceneViewer?.Context as MeshRenderContext)?.ErrorText;

    #endregion

    #region UI Event Handlers & Optional Mesh Picker

    private void PreviewMeshSelect_Click(object sender, RoutedEventArgs e)
    {
        if (_disposed || CurrentLoadedExport == null
            || sender is not Button { Tag: string componentName }
            || !Enum.TryParse(componentName, out PreviewActorModelComponent component))
        {
            return;
        }

        var choices = new List<string>();
        var localMeshMap = new Dictionary<string, ExportEntry>(StringComparer.Ordinal);
        var dbMeshMap = new Dictionary<string, MeshRecord>(StringComparer.OrdinalIgnoreCase);

        if (component != PreviewActorModelComponent.Body)
        {
            choices.Add(PreviewActorModelDefaults.NoneMeshName);
        }

        choices.Add(BrowsePackageOption);

        // Local SkeletalMesh exports in the currently open package (always live, no scan required)
        if (CurrentLoadedExport.FileRef != null)
        {
            foreach (ExportEntry localSkm in CurrentLoadedExport.FileRef.Exports
                         .Where(exp => !exp.IsDefaultObject && exp.ClassName == "SkeletalMesh")
                         .OrderBy(exp => exp.ObjectName.Instanced, StringComparer.OrdinalIgnoreCase))
            {
                string label = $"{CurrentPackagePrefix}{localSkm.ObjectName.Instanced} (#{localSkm.UIndex})";
                if (localMeshMap.TryAdd(label, localSkm))
                {
                    choices.Add(label);
                }
            }
        }

        // Optional AssetDB skeleton meshes if a current database happens to be loaded for this game
        if (_optionalMeshDatabase?.Game == CurrentLoadedExport.Game && _optionalDatabaseMeshes.Count > 0)
        {
            foreach (MeshRecord mesh in _optionalDatabaseMeshes)
            {
                if (!PreviewActorModelDefaults.IsNone(mesh) && dbMeshMap.TryAdd(mesh.MeshName, mesh))
                {
                    choices.Add(mesh.MeshName);
                }
            }
        }

        string currentText = GetPreviewMeshTextBox(component).Text;
        string defaultSelection = string.IsNullOrEmpty(currentText) && component != PreviewActorModelComponent.Body
            ? PreviewActorModelDefaults.NoneMeshName
            : currentText;

        string selected = StringSelectorDialog.GetValue(
            this,
            $"Select the preview actor {component.ToString().ToLowerInvariant()} model.",
            $"Select {component} Model",
            choices,
            defaultSelection);

        if (string.IsNullOrEmpty(selected))
        {
            return;
        }

        if (string.Equals(selected, PreviewActorModelDefaults.NoneMeshName, StringComparison.Ordinal))
        {
            _selectedMeshSources[component] = new PreviewMeshSource(PreviewActorModelDefaults.NoneMeshName, null, 0, IsNone: true);
            _selectedMeshGame = CurrentLoadedExport.Game;
            GetPreviewMeshTextBox(component).Text = PreviewActorModelDefaults.NoneMeshName;
            AnimPreviewControl.ClearSkeletalMesh(component);
            return;
        }

        if (string.Equals(selected, BrowsePackageOption, StringComparison.Ordinal))
        {
            BrowseExternalMesh(component);
            return;
        }

        if (localMeshMap.TryGetValue(selected, out ExportEntry localMesh))
        {
            var source = new PreviewMeshSource(localMesh.ObjectName.Instanced, null, localMesh.UIndex, IsFromCurrentPackage: true);
            if (LoadPreviewMeshSource(component, source, CurrentLoadedExport.FileRef, replayAfterBodyLoad: true))
            {
                _selectedMeshSources[component] = source;
                _selectedMeshGame = CurrentLoadedExport.Game;
            }
            return;
        }

        if (dbMeshMap.TryGetValue(selected, out MeshRecord dbMesh))
        {
            PreviewMeshSource source = ResolveMeshRecordToSource(dbMesh);
            if (source == null)
            {
                StatusText = $"Could not resolve mesh '{dbMesh.MeshName}' to an installed package.";
                return;
            }

            if (LoadPreviewMeshSource(component, source, CurrentLoadedExport.FileRef, replayAfterBodyLoad: true))
            {
                _selectedMeshSources[component] = source;
                _selectedMeshGame = CurrentLoadedExport.Game;
            }
        }
    }

    private void BrowseExternalMesh(PreviewActorModelComponent component)
    {
        var dlg = new OpenFileDialog
        {
            Title = $"Select Package Containing {component} SkeletalMesh",
            Filter = "Package files (*.pcc;*.sfm;*.upk;*.u)|*.pcc;*.sfm;*.upk;*.u|All files (*.*)|*.*"
        };

        string rootPath = CurrentLoadedExport != null
            ? MEDirectories.GetDefaultGamePath(CurrentLoadedExport.Game)
            : null;
        if (!string.IsNullOrEmpty(rootPath) && Directory.Exists(rootPath))
        {
            dlg.InitialDirectory = rootPath;
        }

        if (DirectoryMemory.ShowDialog(dlg, Window.GetWindow(this)) != true)
        {
            return;
        }

        try
        {
            using IMEPackage pkg = MEPackageHandler.OpenMEPackage(dlg.FileName);
            ExportEntry selectedMesh = EntrySelector.GetEntry<ExportEntry>(
                Window.GetWindow(this),
                pkg,
                $"Select {component} SkeletalMesh",
                entry => !entry.IsDefaultObject && entry.ClassName == "SkeletalMesh");
            if (selectedMesh == null)
            {
                return;
            }

            var source = new PreviewMeshSource(selectedMesh.ObjectName.Instanced, dlg.FileName, selectedMesh.UIndex);
            AnimPreviewControl.LoadSkeletalMesh(component, selectedMesh);
            GetPreviewMeshTextBox(component).Text = source.MeshName;
            _selectedMeshSources[component] = source;
            _selectedMeshGame = CurrentLoadedExport?.Game ?? pkg.Game;

            if (component == PreviewActorModelComponent.Body)
            {
                _loadedMeshGame = CurrentLoadedExport?.Game ?? pkg.Game;
                if (CurrentLoadedExport != null)
                {
                    PlayCurrentExport();
                }
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(Window.GetWindow(this), $"Could not load SkeletalMesh: {ex.Message}",
                "Animation Preview", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ResetPreviewModels_Click(object sender, RoutedEventArgs e)
    {
        if (_disposed || CurrentLoadedExport == null || !IsViewportReadyAndVisible())
        {
            return;
        }

        _selectedMeshSources.Clear();
        _selectedMeshGame = null;
        _loadedMeshGame = null;
        _ = EnsurePreviewModelsLoadedAsync(CurrentLoadedExport, forceResetDefaults: true);
    }

    private void EnsureOptionalDatabaseLoading(MEGame game)
    {
        if (_optionalDatabaseGame == game && (_optionalMeshDatabase?.Game == game || _optionalDatabaseLoadTask is { IsCompleted: false }))
        {
            return;
        }

        CancelOptionalDatabaseLoad();
        _optionalDatabaseGame = game;
        _optionalMeshDatabase = null;
        _optionalDatabaseFilePaths = [];
        _optionalDatabaseMeshes = [];

        string dbPath = AssetDatabaseWindow.GetDBPath(game);
        if (!File.Exists(dbPath))
        {
            return;
        }

        var cts = new CancellationTokenSource();
        _optionalDatabaseCts = cts;
        CancellationToken ct = cts.Token;

        _optionalDatabaseLoadTask = Task.Run(async () =>
        {
            try
            {
                var db = new AssetDB();
                await AssetDatabaseWindow.LoadDatabase(dbPath, game, db, ct);
                ct.ThrowIfCancellationRequested();
                if (db.DatabaseVersion != AssetDatabaseWindow.dbCurrentBuild)
                {
                    return;
                }

                Dictionary<int, string> filePaths = await AssetDatabaseFilePathResolver.BuildIndexAsync(db, game, ct);
                ct.ThrowIfCancellationRequested();

                List<MeshRecord> skeletonMeshes = db.Meshes
                    .Where(m => m.IsSkeleton)
                    .OrderBy(m => m.MeshName, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                await Dispatcher.InvokeAsync(() =>
                {
                    if (_disposed || ct.IsCancellationRequested || _optionalDatabaseGame != game)
                    {
                        return;
                    }

                    _optionalMeshDatabase = db;
                    _optionalDatabaseFilePaths = filePaths;
                    _optionalDatabaseMeshes = skeletonMeshes;
                });
            }
            catch
            {
                // Optional mesh catalog load failure is non-fatal; live preview does not depend on AssetDB.
            }
        }, ct);
    }

    private PreviewMeshSource ResolveMeshRecordToSource(MeshRecord mesh)
    {
        if (mesh == null || _optionalMeshDatabase == null)
        {
            return null;
        }

        foreach (MeshUsage usage in PreviewActorModelDefaults.GetUsages(mesh, _optionalMeshDatabase, baseGameOnly: false))
        {
            if (usage.FileKey < 0 || usage.FileKey >= _optionalMeshDatabase.FileList.Count)
            {
                continue;
            }

            if (_optionalDatabaseFilePaths.TryGetValue(usage.FileKey, out string filePath) && File.Exists(filePath))
            {
                return new PreviewMeshSource(mesh.MeshName, filePath, usage.UIndex);
            }
        }

        return null;
    }

    private TextBox GetPreviewMeshTextBox(PreviewActorModelComponent component) => component switch
    {
        PreviewActorModelComponent.Body => PreviewBodyMeshTextBox,
        PreviewActorModelComponent.Head => PreviewHeadMeshTextBox,
        PreviewActorModelComponent.Hair => PreviewHairMeshTextBox,
        _ => throw new ArgumentOutOfRangeException(nameof(component))
    };

    private void ClearMeshTextBoxes()
    {
        PreviewBodyMeshTextBox.Clear();
        PreviewHeadMeshTextBox.Clear();
        PreviewHairMeshTextBox.Clear();
    }

    private void ClearCurrentPackageMeshSources()
    {
        List<PreviewActorModelComponent> toRemove = _selectedMeshSources
            .Where(kvp => kvp.Value.IsFromCurrentPackage)
            .Select(kvp => kvp.Key)
            .ToList();
        foreach (PreviewActorModelComponent key in toRemove)
        {
            _selectedMeshSources.Remove(key);
        }
    }

    private void CancelMeshLoad()
    {
        _meshLoadCts?.Cancel();
        _meshLoadCts?.Dispose();
        _meshLoadCts = null;
    }

    private void CancelOptionalDatabaseLoad()
    {
        _optionalDatabaseCts?.Cancel();
        _optionalDatabaseCts?.Dispose();
        _optionalDatabaseCts = null;
    }

    #endregion
}
