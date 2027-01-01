using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorer.Misc;
using LegendaryExplorer.Misc.AppSettings;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace LegendaryExplorer.Tools.AssetDatabase.VFXPreview;

public partial class VfxPreviewControl : UserControl, INotifyPropertyChanged, IDisposable
{
    private readonly IVfxSourceAdapter sourceAdapter = new VfxSourceAdapter();
    private readonly DispatcherTimer statusTimer;
    private string statusText = "Select a VFX to preview.";
    private string warningText;
    private bool isDisposed;

    public event PropertyChangedEventHandler PropertyChanged;
    public VfxPreviewRenderContext RenderContext { get; } = new();
    public Array ShadingModes { get; } = Enum.GetValues<VfxPreviewShadingMode>();
    public Array Backgrounds { get; } = Enum.GetValues<VfxPreviewBackground>();

    public string StatusText
    {
        get => statusText;
        private set => SetProperty(ref statusText, value);
    }

    public string WarningText
    {
        get => warningText;
        private set => SetProperty(ref warningText, value);
    }

    public bool Loop
    {
        get => RenderContext.Simulation.Loop;
        set
        {
            RenderContext.Simulation.Loop = value;
            OnPropertyChanged();
        }
    }

    public VfxPreviewShadingMode ShadingMode
    {
        get => RenderContext.ShadingMode;
        set
        {
            RenderContext.ShadingMode = value;
            Viewport.MarkRenderDirty();
            OnPropertyChanged();
        }
    }

    public bool UseGameShader
    {
        get => RenderContext.UseGameShader;
        set
        {
            RenderContext.UseGameShader = value;
            WarningText = RenderContext.RuntimeWarning;
            Viewport.MarkRenderDirty();
            OnPropertyChanged();
        }
    }

    public VfxPreviewBackground PreviewBackground
    {
        get => RenderContext.Background;
        set
        {
            RenderContext.Background = value;
            Viewport.MarkRenderDirty();
            OnPropertyChanged();
            OnPropertyChanged(nameof(Background));
        }
    }

    public new VfxPreviewBackground Background
    {
        get => PreviewBackground;
        set => PreviewBackground = value;
    }

    public bool ShowAxis
    {
        get => RenderContext.ShowAxis;
        set => SetOverlay(value, current => RenderContext.ShowAxis = current);
    }

    public bool ShowGrid
    {
        get => RenderContext.ShowGrid;
        set => SetOverlay(value, current => RenderContext.ShowGrid = current);
    }

    public bool ShowGround
    {
        get => RenderContext.ShowGroundPlane;
        set => SetOverlay(value, current => RenderContext.ShowGroundPlane = current);
    }

    public bool ShowBounds
    {
        get => RenderContext.ShowBoundingBox;
        set => SetOverlay(value, current => RenderContext.ShowBoundingBox = current);
    }

    public bool ShowOrigin
    {
        get => RenderContext.ShowOrigin;
        set => SetOverlay(value, current => RenderContext.ShowOrigin = current);
    }

    public bool HideActor
    {
        get => RenderContext.HideActor;
        set => SetOverlay(value, current => RenderContext.HideActor = current);
    }

    public VfxPreviewControl()
    {
        InitializeComponent();
        Viewport.Context = RenderContext;
        statusTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(200)
        };
        statusTimer.Tick += StatusTimer_Tick;
        Loaded += VfxPreviewControl_Loaded;
        Unloaded += VfxPreviewControl_Unloaded;
        IsVisibleChanged += VfxPreviewControl_IsVisibleChanged;
    }

    private void VfxPreviewControl_Loaded(object sender, RoutedEventArgs e)
    {
        if (!IsVisible)
        {
            return;
        }

        ActivateVfxPreview();
    }

    private void VfxPreviewControl_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible && IsLoaded)
        {
            ActivateVfxPreview();
        }
        else if (!IsVisible)
        {
            DeactivateVfxPreview();
        }
    }

    private void ActivateVfxPreview()
    {
        if (isDisposed)
        {
            return;
        }
        RenderContext.ApplyTheme(Settings.Global_DarkMode_Enabled);
        ThemeManager.ThemeChanged -= ThemeManager_ThemeChanged;
        ThemeManager.ThemeChanged += ThemeManager_ThemeChanged;
        statusTimer.Start();
        Viewport.SetShouldRender(true);
        Viewport.MarkRenderDirty();
    }

    private void DeactivateVfxPreview()
    {
        ThemeManager.ThemeChanged -= ThemeManager_ThemeChanged;
        statusTimer.Stop();
        Viewport.SetShouldRender(false);
    }

    private void VfxPreviewControl_Unloaded(object sender, RoutedEventArgs e)
    {
        DeactivateVfxPreview();
    }

    private void ThemeManager_ThemeChanged(object sender, bool isDarkMode)
    {
        RenderContext.ApplyTheme(isDarkMode);
        Viewport.MarkRenderDirty();
    }

    public void LoadExport(ExportEntry export, Func<ImportEntry, IEnumerable<VfxImportFallback>> fallbackResolver = null)
    {
        if (isDisposed)
        {
            return;
        }
        if (export is null || !sourceAdapter.CanAdapt(export))
        {
            UnloadExport();
            WarningText = export is null ? null : $"{export.ClassName} is not supported by the VFX preview source adapter.";
            return;
        }

        try
        {
            // Release packages cached from previously previewed VFX before adapting the next export
            // so browsing many particle systems does not leak open packages in memory, while keeping
            // any packages referenced by loaded actor meshes alive.
            RenderContext.ReleaseTransientPackages();
            VfxPreviewDefinition definition = sourceAdapter.CreateDefinition(export, RenderContext.PackageCache);
            RenderContext.Load(definition, fallbackResolver);
            WarningText = RenderContext.RuntimeWarning;
            Viewport.MarkRenderDirty();
            StatusTimer_Tick(null, EventArgs.Empty);
        }
        catch (Exception exception)
        {
            RenderContext.Unload();
            StatusText = "Preview could not be loaded.";
            WarningText = exception.Message;
        }
    }

    public void LoadActorMesh(PreviewActorModelComponent component, ExportEntry skeletalMeshExport)
    {
        if (isDisposed)
        {
            return;
        }
        try
        {
            RenderContext.LoadActorMesh(component, skeletalMeshExport);
            if (component == PreviewActorModelComponent.Body)
            {
                RenderContext.Focus();
            }
        }
        catch (Exception exception)
        {
            RenderContext.ErrorText = $"Actor {component.ToString().ToLowerInvariant()} could not be loaded: {exception.Message}";
        }
        Viewport.MarkRenderDirty();
    }

    public void ClearActorMesh(PreviewActorModelComponent component)
    {
        if (isDisposed)
        {
            return;
        }
        RenderContext.ClearActorMesh(component);
        Viewport.MarkRenderDirty();
    }

    public void UnloadExport()
    {
        if (isDisposed)
        {
            return;
        }
        RenderContext.Unload();
        StatusText = "Select a VFX to preview.";
        WarningText = null;
        Viewport.MarkRenderDirty();
    }

    public void ShowUnavailable(string warning)
    {
        if (isDisposed)
        {
            return;
        }
        RenderContext.Unload();
        StatusText = "Preview unavailable.";
        WarningText = warning;
        Viewport.MarkRenderDirty();
    }

    private void StatusTimer_Tick(object sender, EventArgs e)
    {
        if (isDisposed || RenderContext.Simulation.Definition is null)
        {
            return;
        }

        string playback = RenderContext.Simulation.IsPlaying ? "Playing" : "Paused";
        StatusText = $"{RenderContext.Simulation.Definition.Name} — {playback} — {RenderContext.Simulation.Time:F2}s — {RenderContext.Simulation.ParticleCount:N0} particles";
        WarningText = RenderContext.RuntimeWarning;
    }

    public void Dispose()
    {
        if (isDisposed)
        {
            return;
        }
        isDisposed = true;
        DeactivateVfxPreview();
        statusTimer.Tick -= StatusTimer_Tick;
        Loaded -= VfxPreviewControl_Loaded;
        Unloaded -= VfxPreviewControl_Unloaded;
        IsVisibleChanged -= VfxPreviewControl_IsVisibleChanged;
        RenderContext.Unload();
        Viewport?.Dispose();
    }

    private void Play_Click(object sender, RoutedEventArgs e)
    {
        RenderContext.Simulation.Play();
        Viewport.MarkRenderDirty();
    }

    private void Pause_Click(object sender, RoutedEventArgs e) => RenderContext.Simulation.Pause();

    private void Restart_Click(object sender, RoutedEventArgs e)
    {
        RenderContext.Restart();
        Viewport.MarkRenderDirty();
    }

    private void Focus_Click(object sender, RoutedEventArgs e) => FocusPreview();

    public void FocusPreview()
    {
        RenderContext.Focus();
        Viewport.MarkRenderDirty();
    }

    private void ClearActorEffects_Click(object sender, RoutedEventArgs e)
    {
        RenderContext.ClearAllActorEffects();
        Viewport.MarkRenderDirty();
    }

    private void SetOverlay(bool value, Action<bool> setter, [CallerMemberName] string propertyName = null)
    {
        setter(value);
        Viewport.MarkRenderDirty();
        OnPropertyChanged(propertyName);
    }

    private bool SetProperty<T>(ref T field, T value, [CallerMemberName] string propertyName = null)
    {
        if (Equals(field, value))
        {
            return false;
        }
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
