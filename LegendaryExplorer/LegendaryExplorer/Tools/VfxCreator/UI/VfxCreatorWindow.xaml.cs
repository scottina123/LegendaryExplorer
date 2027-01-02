using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.SharedUI.Bases;
using LegendaryExplorer.Tools.AssetDatabase.VFXPreview;
using LegendaryExplorer.Tools.LevelEditor;
using LegendaryExplorer.Tools.VfxCreator.Meshes;
using LegendaryExplorer.Tools.VfxCreator.Models;
using LegendaryExplorer.Tools.VfxCreator.Presets;
using LegendaryExplorer.Tools.VfxCreator.Preview;
using LegendaryExplorer.Tools.VfxCreator.Randomization;
using LegendaryExplorer.Tools.VfxCreator.Serialization;
using LegendaryExplorer.Tools.VfxCreator.Textures;
using LegendaryExplorerCore.Packages;

namespace LegendaryExplorer.Tools.VfxCreator.UI;

public partial class VfxCreatorWindow : TrackingNotifyPropertyChangedWindowBase
{
    private readonly VfxCreatorRenderContext renderContext = new();
    private readonly UndoHistory undoHistory = new();
    private readonly DispatcherTimer statsTimer;
    private readonly List<VfxPresetDescriptor> allPresets = [];

    private IMEPackage targetPackage;
    private bool ownsTargetPackage;
    private bool isAssignmentSession;
    // Set while editing the particle system of an emitter, which is saved as a clone
    private VfxEmitterSession emitterSession;
    private VfxProjectDocument document;
    private VfxEmitterDocument selectedEmitter;
    private VfxMacroControls lastAppliedMacros = new();
    private VfxProjectDocument pendingDragSnapshot;
    private bool suppressUi;

    public ExportEntry CreatedOrEditedParticleSystem { get; private set; }
    public ICommand UndoCommand { get; }
    public ICommand RedoCommand { get; }
    public IEnumerable<string> UndoDescriptions => undoHistory.UndoDescriptions;
    public IEnumerable<string> RedoDescriptions => undoHistory.RedoDescriptions;

    public VfxCreatorWindow() : base("VFX Creator", true)
    {
        UndoCommand = new RelayCommand(p => Undo(p is int n ? n : 1), _ => undoHistory.CanUndo);
        RedoCommand = new RelayCommand(p => Redo(p is int n ? n : 1), _ => undoHistory.CanRedo);
        undoHistory.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(UndoHistory.UndoDescriptions) or nameof(UndoHistory.RedoDescriptions))
            {
                OnPropertyChanged(e.PropertyName);
            }
            CommandManager.InvalidateRequerySuggested();
        };

        randomizerTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(150) };
        randomizerTimer.Tick += RandomizerTimer_Tick;
        RandomizerOptions.PropertyChanged += RandomizerOptions_PropertyChanged;

        DataContext = this;
        InitializeComponent();

        Viewport3D.Context = renderContext;
        renderContext.PreviewChanged += ShowPreviewWarnings;
        PopulateStaticComboSources();
        WireChildControlEvents();

        statsTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
        statsTimer.Tick += StatsTimer_Tick;

        Loaded += VfxCreatorWindow_Loaded;
        Closing += VfxCreatorWindow_Closing;

        LoadPresetCatalog();
        LoadDocument(VfxProjectDocument.CreateEmpty(MEGame.LE3), resetUndo: true, resetSim: true);
    }

    /// <summary>Opens the VFX Creator in standalone mode targeting an optional package or existing ParticleSystem export.</summary>
    /// <param name="emitter">The emitter the particle system was opened from, if any: it's then saved as a clone that the emitter is given</param>
    public static VfxCreatorWindow OpenStandalone(IMEPackage package = null, ExportEntry particleSystemExport = null, Window owner = null, ExportEntry emitter = null)
    {
        var win = new VfxCreatorWindow();
        if (owner is not null) win.Owner = owner;
        if (particleSystemExport is not null)
        {
            win.AttachPackage((emitter ?? particleSystemExport).FileRef, ownsPackage: false, assignmentMode: false);
            win.LoadExistingParticleSystem(particleSystemExport, emitter);
        }
        else if (package is not null)
        {
            win.AttachPackage(package, ownsPackage: false, assignmentMode: false);
        }
        win.Show();
        return win;
    }

    /// <summary>
    /// Opens the VFX Creator as a modal creation/assignment workflow (used by Package Editor and Level Editor).
    /// Returns the created/updated <c>ParticleSystem</c> export, or null if canceled without touching the package.
    /// </summary>
    public static ExportEntry OpenForAssignment(Window owner, IMEPackage destinationPackage, ExportEntry existingParticleSystem = null, string commitButtonText = "Create & Assign VFX",
        ExportEntry emitter = null)
    {
        var win = new VfxCreatorWindow { Owner = owner };
        win.AttachPackage(destinationPackage, ownsPackage: false, assignmentMode: true, commitButtonText: commitButtonText);
        if (existingParticleSystem is not null)
        {
            win.LoadExistingParticleSystem(existingParticleSystem, emitter);
        }
        return win.ShowDialog() == true ? win.CreatedOrEditedParticleSystem : null;
    }

    public void AttachPackage(IMEPackage package, bool ownsPackage, bool assignmentMode, string commitButtonText = null)
    {
        if (ownsTargetPackage && targetPackage is not null && !ReferenceEquals(targetPackage, package))
        {
            targetPackage.Release();
        }
        targetPackage = package;
        ownsTargetPackage = ownsPackage;
        isAssignmentSession = assignmentMode;

        if (document is not null && package is not null)
        {
            document.TargetGame = package.Game;
        }

        SaveCommitButton.Content = commitButtonText ?? (assignmentMode ? "Create & Assign VFX" : "Save to Package");
        CancelSessionButton.Visibility = assignmentMode ? Visibility.Visible : Visibility.Collapsed;
        TargetPackageBadge.Text = package is null
            ? "Standalone (Open or Save to a package)"
            : $"{package.Game} · {Path.GetFileName(package.FilePath ?? "Memory Package")}";
        SyncSystemControls();
    }

    /// <param name="emitter">The emitter it was opened from, if any: it's then saved as a clone that the emitter is given</param>
    public void LoadExistingParticleSystem(ExportEntry psysExport, ExportEntry emitter = null)
    {
        emitterSession = emitter is null ? null : new VfxEmitterSession(emitter);
        VfxProjectDocument loaded = emitterSession?.Load(psysExport) ?? VfxPackageReader.ReadFromExport(psysExport);
        LoadDocument(loaded, resetUndo: true, resetSim: true);
        StatusText.Text = emitter is null
            ? $"Loaded existing ParticleSystem: {psysExport.InstancedFullPath}"
            : $"Loaded {psysExport.ObjectName.Instanced} from {emitter.ObjectName.Instanced}. Saving makes a clone and leaves the original as it is.";
    }

    private void PopulateStaticComboSources()
    {
        TargetGameCombo.ItemsSource = new[] { MEGame.LE3, MEGame.LE2, MEGame.LE1, MEGame.ME3, MEGame.ME2, MEGame.ME1, MEGame.UDK };
        ShadingModeCombo.ItemsSource = Enum.GetValues<VfxPreviewShadingMode>();
        ShadingModeCombo.SelectedItem = VfxPreviewShadingMode.Unlit;
        SpawnShapeCombo.ItemsSource = Enum.GetValues<VfxSpawnShapeType>();
        MeshShapeCombo.ItemsSource = Enum.GetValues<VfxMeshShape>();
        RenderModeCombo.ItemsSource = Enum.GetValues<VfxCreatorRenderMode>();
        ScreenAlignCombo.ItemsSource = Enum.GetValues<VfxScreenAlignment>();
        AxisLockCombo.ItemsSource = Enum.GetValues<VfxAxisLock>();
        SortModeCombo.ItemsSource = Enum.GetValues<VfxSortMode>();
        MatSourceCombo.ItemsSource = Enum.GetValues<VfxMaterialSourceKind>();
        MatPresetCombo.ItemsSource = Enum.GetValues<VfxMaterialPresetKind>();
        MatBlendCombo.ItemsSource = Enum.GetValues<VfxBlendMode>();
        PresetCategoryCombo.ItemsSource = VfxPresetCatalog.Categories;
        PresetCategoryCombo.SelectedIndex = 0;
    }

    private void WireChildControlEvents()
    {
        TimelineControl.ScrubRequested += t =>
        {
            renderContext.SeekTo(t, keepPlaying: false);
            Viewport3D.MarkRenderDirty();
        };
        TimelineControl.FrameStepRequested += delta =>
        {
            renderContext.StepFrame(delta);
            Viewport3D.MarkRenderDirty();
        };
        TimelineControl.PlaybackSpeedChanged += spd => renderContext.PlaybackSpeed = spd;
        TimelineControl.EmitterSelected += em => EmittersListBox.SelectedItem = em;
        TimelineControl.TimingEditStarted += () => pendingDragSnapshot = document?.Clone();
        TimelineControl.EmitterTimingChanged += () =>
        {
            SyncEmitterControls();
            PushPreviewUpdate(resetSim: false);
        };
        TimelineControl.TimingEditCommitted += () =>
        {
            if (pendingDragSnapshot is not null)
            {
                RecordUndo("Adjust emitter timeline", "timeline", pendingDragSnapshot);
                pendingDragSnapshot = null;
            }
        };

        CurveEditor.CurveEditStarted += () => pendingDragSnapshot = document?.Clone();
        CurveEditor.CurveChanged += () => PushPreviewUpdate(resetSim: false);
        CurveEditor.CurveEditCommitted += () =>
        {
            if (pendingDragSnapshot is not null)
            {
                RecordUndo("Edit property curve", "curve", pendingDragSnapshot);
                pendingDragSnapshot = null;
            }
        };

        TextureStudio.TextureModified += tex =>
        {
            renderContext.RefreshProceduralTexture(tex);
            SyncTexturePickers();
            Viewport3D.MarkRenderDirty();
        };
        TextureStudio.AssignTextureRequested += tex =>
        {
            if (selectedEmitter is null) return;
            VfxProjectDocument before = document.Clone();
            selectedEmitter.Material.DiffuseTextureId = tex.Id;
            if (tex.Flipbook.IsEnabled)
            {
                selectedEmitter.SubImagesHorizontal = tex.Flipbook.Columns;
                selectedEmitter.SubImagesVertical = tex.Flipbook.Rows;
                selectedEmitter.SubUVFrameRate = tex.Flipbook.AnimationSpeed;
                selectedEmitter.SubUVInterpolation = VfxSubUVInterpolation.LinearBlend;
                selectedEmitter.RenderMode = VfxCreatorRenderMode.SubUV;
            }
            RecordUndo($"Assign texture {tex.Name}", null, before);
            SyncEmitterControls();
            PushPreviewUpdate(resetSim: false);
            StatusText.Text = $"Assigned texture '{tex.Name}' to emitter '{selectedEmitter.Name}'.";
        };
        TextureStudio.SaveTextureExportRequested += SaveSingleTextureToPackage;
        TextureStudio.PickPackageTextureRequested += PickExistingTextureFromPackage;
    }

    private void VfxCreatorWindow_Loaded(object sender, RoutedEventArgs e)
    {
        Viewport3D.SetShouldRender(true);
        Viewport3D.MarkRenderDirty();
        statsTimer.Start();
    }

    private void VfxCreatorWindow_Closing(object sender, CancelEventArgs e)
    {
        statsTimer.Stop();
        randomizerTimer.Stop();
        lastRandomizerOptions = RandomizerOptions.Clone();
        Viewport3D.SetShouldRender(false);
        Viewport3D.Dispose();
        if (ownsTargetPackage)
        {
            targetPackage?.Release();
            targetPackage = null;
        }
    }

    private void StatsTimer_Tick(object sender, EventArgs e)
    {
        VfxPreviewStats stats = renderContext.GetStats();
        string hud = $"Particles: {stats.ActiveParticles}  |  Emitters: {stats.ActiveEmitters}  |  Sim: {stats.LastSimMilliseconds:0.00} ms";
        ViewportHudText.Text = hud;
        StatsStatusText.Text = hud;
        if (renderContext.Simulation.IsPlaying)
        {
            TimelineControl.SetCurrentTime(stats.CurrentTime);
        }
    }

    private void LoadPresetCatalog()
    {
        allPresets.Clear();
        allPresets.AddRange(VfxPresetCatalog.BuiltInPresets);
        allPresets.AddRange(VfxUserPresetStore.LoadCustomEffectPresets());
        ApplyPresetFilter();
    }

    private void ApplyPresetFilter()
    {
        if (PresetsListBox is null) return;
        string query = PresetSearchBox?.Text?.Trim() ?? string.Empty;
        string category = PresetCategoryCombo?.SelectedItem as string ?? "All";

        IEnumerable<VfxPresetDescriptor> filtered = allPresets;
        if (!string.Equals(category, "All", StringComparison.OrdinalIgnoreCase))
        {
            filtered = filtered.Where(p => string.Equals(p.Category, category, StringComparison.OrdinalIgnoreCase));
        }
        if (!string.IsNullOrEmpty(query))
        {
            filtered = filtered.Where(p =>
                p.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                p.Category.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                p.Description.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        PresetsListBox.ItemsSource = filtered.ToList();
    }

    private void LoadDocument(VfxProjectDocument doc, bool resetUndo, bool resetSim)
    {
        document = doc;
        if (targetPackage is not null) document.TargetGame = targetPackage.Game;
        if (resetUndo) undoHistory.Clear();

        suppressUi = true;
        try
        {
            document.MacroControls.Reset();
            lastAppliedMacros = document.MacroControls.Clone();
            MacroIntensitySlider.Value = 1;
            MacroSizeSlider.Value = 1;
            MacroDensitySlider.Value = 1;
            MacroSpeedSlider.Value = 1;
            MacroDurationSlider.Value = 1;
            MacroTintPicker.SelectedColor = Colors.White;
            MacroWindXBox.Value = 0;
            MacroWindYBox.Value = 0;

            EmittersListBox.ItemsSource = document.Emitters;
            selectedEmitter = document.Emitters.FirstOrDefault();
            EmittersListBox.SelectedItem = selectedEmitter;
            TextureStudio.BindTextures(document.Textures, targetPackage, selectedEmitter?.Material.DiffuseTextureId);
        }
        finally
        {
            suppressUi = false;
        }

        SyncSystemControls();
        SyncEmitterControls();
        PushPreviewUpdate(resetSim);
    }

    private void ApplyUndoSnapshot(VfxProjectDocument snapshot)
    {
        Guid? prevId = selectedEmitter?.Id;
        document = snapshot;
        suppressUi = true;
        try
        {
            EmittersListBox.ItemsSource = document.Emitters;
            selectedEmitter = (prevId.HasValue ? document.Emitters.FirstOrDefault(e => e.Id == prevId.Value) : null)
                              ?? document.Emitters.FirstOrDefault();
            EmittersListBox.SelectedItem = selectedEmitter;
            TextureStudio.BindTextures(document.Textures, targetPackage, selectedEmitter?.Material.DiffuseTextureId);
        }
        finally
        {
            suppressUi = false;
        }
        SyncSystemControls();
        SyncEmitterControls();
        PushPreviewUpdate(resetSim: false);
    }

    private void RecordUndo(string description, string mergeKey, VfxProjectDocument beforeSnapshot)
    {
        if (beforeSnapshot is null || document is null) return;
        undoHistory.Push(new VfxDocumentUndoAction(description, mergeKey, beforeSnapshot, document, ApplyUndoSnapshot));
    }

    private void Undo(int steps = 1)
    {
        for (int i = 0; i < Math.Max(1, steps) && undoHistory.CanUndo; i++) undoHistory.Undo();
    }

    private void Redo(int steps = 1)
    {
        for (int i = 0; i < Math.Max(1, steps) && undoHistory.CanRedo; i++) undoHistory.Redo();
    }

    private void PushPreviewUpdate(bool resetSim)
    {
        if (document is null) return;
        renderContext.LoadDocument(document, selectedEmitter, targetPackage, resetSim, emitterSession?.SourcePackage);
        TimelineControl.SetEmitters(document.Emitters, selectedEmitter);
        CurveEditor.SetEmitter(selectedEmitter);
        ShowPreviewWarnings();
    }

    private void ShowPreviewWarnings()
    {
        if (renderContext.SimulationWarnings.Count > 0)
        {
            WarningBanner.Visibility = Visibility.Visible;
            WarningBannerText.Text = string.Join("  ·  ", renderContext.SimulationWarnings);
        }
        else
        {
            WarningBanner.Visibility = Visibility.Collapsed;
        }
        Viewport3D.MarkRenderDirty();
    }

    private void SyncSystemControls()
    {
        if (document is null) return;
        suppressUi = true;
        try
        {
            SystemNameBox.Text = document.Name;
            DestGroupBox.Text = document.DestinationGroup;
            TargetGameCombo.SelectedItem = document.TargetGame;
            TargetGameCombo.IsEnabled = targetPackage is null;
            WarmupBox.Value = document.WarmupTime;
            SysDelayBox.Value = document.SystemDelay;
            LodDistBox.Value = document.LodDistance;
            MaxDrawDistBox.Value = document.MaxDrawDistance;
            UseFixedBoundsCheck.IsChecked = document.UseFixedBounds;
            BoundsHalfXBox.Value = Math.Max(10f, (document.BoundsMaxX - document.BoundsMinX) * 0.5f);
            BoundsHalfYBox.Value = Math.Max(10f, (document.BoundsMaxY - document.BoundsMinY) * 0.5f);
            BoundsHalfZBox.Value = Math.Max(10f, (document.BoundsMaxZ - document.BoundsMinZ) * 0.5f);
        }
        finally
        {
            suppressUi = false;
        }
    }

    private void SyncTexturePickers()
    {
        if (document is null) return;
        suppressUi = true;
        try
        {
            DiffuseTextureCombo.ItemsSource = document.Textures;
            NormalTextureCombo.ItemsSource = document.Textures;
            if (selectedEmitter is not null)
            {
                DiffuseTextureCombo.SelectedItem = document.FindTexture(selectedEmitter.Material.DiffuseTextureId);
                NormalTextureCombo.SelectedItem = document.FindTexture(selectedEmitter.Material.NormalTextureId);
            }
        }
        finally
        {
            suppressUi = false;
        }
    }

    private void SyncEmitterControls()
    {
        suppressUi = true;
        try
        {
            VfxEmitterDocument em = selectedEmitter;
            if (em is null) return;

            EmitterNameBox.Text = em.Name;

            // Emission
            SpawnRateBox.Value = em.SpawnRate.Mode == VfxDistributionMode.UniformRange ? em.SpawnRate.Min : em.SpawnRate.Constant;
            SpawnRateRandCheck.IsChecked = em.SpawnRate.Mode == VfxDistributionMode.UniformRange;
            SpawnRateMaxBox.Value = em.SpawnRate.Max;
            DelayBox.Value = em.Delay;
            DurationBox.Value = em.Duration;
            InfiniteLoopCheck.IsChecked = em.InfiniteLooping;
            LoopsBox.Value = em.Loops;
            MaxParticlesBox.Value = em.MaxParticles;
            BurstsListBox.ItemsSource = em.Bursts;

            // Spawn Shape
            SpawnShapeCombo.SelectedItem = em.SpawnShape;
            ShapeOffXBox.Value = em.ShapeOffsetX;
            ShapeOffYBox.Value = em.ShapeOffsetY;
            ShapeOffZBox.Value = em.ShapeOffsetZ;
            ShapeDimXBox.Value = em.ShapeDimensionX;
            ShapeDimYBox.Value = em.ShapeDimensionY;
            ShapeDimZBox.Value = em.ShapeDimensionZ;
            ShapeRadiusBox.Value = em.ShapeRadius;
            ShapeInnerRadiusBox.Value = em.ShapeInnerRadius;
            ShapeHeightBox.Value = em.ShapeHeight;
            ConeAngleBox.Value = em.ConeAngleDegrees;
            SurfaceOnlyCheck.IsChecked = em.SurfaceOnly;
            ShapeVelocityCheck.IsChecked = em.ShapeVelocity;
            MeshSurfacePathBox.Text = em.MeshSurfaceAssetPath ?? string.Empty;

            // Lifetime
            LifeMinBox.Value = em.Lifetime.Mode == VfxDistributionMode.UniformRange ? em.Lifetime.Min : em.Lifetime.Constant;
            LifeMaxBox.Value = em.Lifetime.Mode == VfxDistributionMode.UniformRange ? em.Lifetime.Max : em.Lifetime.Constant;

            // Movement
            VelMinXBox.Value = em.InitialVelocity.MinX;
            VelMinYBox.Value = em.InitialVelocity.MinY;
            VelMinZBox.Value = em.InitialVelocity.MinZ;
            VelMaxXBox.Value = em.InitialVelocity.MaxX;
            VelMaxYBox.Value = em.InitialVelocity.MaxY;
            VelMaxZBox.Value = em.InitialVelocity.MaxZ;
            GravityBox.Value = em.Gravity;
            DragBox.Value = em.Drag;
            WindXBox.Value = em.WindX;
            WindYBox.Value = em.WindY;
            WindZBox.Value = em.WindZ;
            TurbStrengthBox.Value = em.TurbulenceStrength;
            TurbFreqBox.Value = em.TurbulenceFrequency;
            OrbitRadBox.Value = em.OrbitRadius;
            OrbitSpdBox.Value = em.OrbitSpeed;
            RadialSpdBox.Value = em.RadialSpeed;
            VelRandBox.Value = em.VelocityRandomization;
            LocalSpaceCheck.IsChecked = em.UseLocalSpace;

            // Appearance
            SizeMinBox.Value = em.InitialSize.Mode == VfxDistributionMode.UniformRange ? em.InitialSize.MinX : em.InitialSize.X;
            SizeMaxBox.Value = em.InitialSize.Mode == VfxDistributionMode.UniformRange ? em.InitialSize.MaxX : em.InitialSize.X;
            InitColorPicker.SelectedColor = em.InitialColor.MediaColor;
            ColorVarSlider.Value = em.ColorVariation;
            OpacitySlider.Value = em.Opacity;
            EmissiveBox.Value = em.EmissiveIntensity;
            RotSpeedMinBox.Value = em.RotationSpeed.Min;
            RotSpeedMaxBox.Value = em.RotationSpeed.Max;
            SizeRandSlider.Value = em.SizeRandomization;

            // Rendering
            RenderModeCombo.SelectedItem = em.RenderMode;
            ScreenAlignCombo.SelectedItem = em.ScreenAlignment;
            AxisLockCombo.SelectedItem = em.AxisLock;
            SortModeCombo.SelectedItem = em.SortMode;
            SubUvHBox.Value = em.SubImagesHorizontal;
            SubUvVBox.Value = em.SubImagesVertical;
            SubUvFpsBox.Value = em.SubUVFrameRate;
            MeshParticlePathBox.Text = em.MeshAssetPath ?? string.Empty;
            BeamXBox.Value = em.BeamTargetX;
            BeamYBox.Value = em.BeamTargetY;
            BeamZBox.Value = em.BeamTargetZ;
            DisableDepthCheck.IsChecked = em.DisableDepthTest;
            MeshShapePanel.Visibility = em.RenderMode == VfxCreatorRenderMode.Mesh ? Visibility.Visible : Visibility.Collapsed;
            MeshShapeCombo.SelectedItem = em.MeshShape.Shape;
            MeshShapeCombo.IsEnabled = string.IsNullOrWhiteSpace(em.MeshAssetPath);
            MeshSeedBox.Value = em.MeshShape.Seed;
            MeshStretchXBox.Value = em.MeshShape.StretchX;
            MeshStretchYBox.Value = em.MeshShape.StretchY;
            MeshStretchZBox.Value = em.MeshShape.StretchZ;
            MeshBendSlider.Value = em.MeshShape.Bend;
            MeshTwistSlider.Value = em.MeshShape.Twist;
            MeshIrregularSlider.Value = em.MeshShape.Irregularity;
            MeshRandomAngleCheck.IsChecked = em.MeshRotation.Mode == VfxDistributionMode.UniformRange;
            MeshTumbleBox.Value = em.MeshRotationRate.Mode == VfxDistributionMode.UniformRange
                ? Math.Max(em.MeshRotationRate.Max.Length(), em.MeshRotationRate.Min.Length()) / MathF.Sqrt(3f)
                : em.MeshRotationRate.Constant.Length() / MathF.Sqrt(3f);

            // Material
            MatSourceCombo.SelectedItem = em.Material.SourceKind;
            MatPresetCombo.SelectedItem = em.Material.PresetKind;
            MatBlendCombo.SelectedItem = em.Material.BlendMode;
            MatNameBox.Text = em.Material.MaterialName;
            MatPathBox.Text = em.Material.SourceKind == VfxMaterialSourceKind.MaterialInstance
                ? (em.Material.ParentMaterialPath ?? string.Empty)
                : (em.Material.ExistingMaterialPath ?? string.Empty);
            MatEmissiveBox.Value = em.Material.EmissiveIntensity;
            MatDistortBox.Value = em.Material.DistortionStrength;
            MatUnlitCheck.IsChecked = em.Material.IsUnlit;
            MatTwoSidedCheck.IsChecked = em.Material.TwoSided;
            MatSoftParticlesCheck.IsChecked = em.Material.SoftParticles;

            // Collision
            CollisionEnabledCheck.IsChecked = em.CollisionEnabled;
            BounceBox.Value = em.Bounce;
            FrictionBox.Value = em.Friction;
            DampXBox.Value = em.DampingX;
            DampYBox.Value = em.DampingY;
            DampZBox.Value = em.DampingZ;
            MaxColBox.Value = em.MaxCollisions;
            KillOnColCheck.IsChecked = em.KillOnCollision;
            StopOnColCheck.IsChecked = em.StopOnCollision;

            // Advanced
            LodLevelBox.Value = em.LodLevel;
            UseSeedCheck.IsChecked = em.UseRandomSeed;
            EmitterSeedBox.Value = em.RandomSeed;
            KillOnDeactCheck.IsChecked = em.KillOnDeactivate;
            KillOnCompCheck.IsChecked = em.KillOnCompleted;
            PreservedModulesText.Visibility = em.PreservedModulesDisplay is not null ? Visibility.Visible : Visibility.Collapsed;
            PreservedModulesText.Text = em.PreservedModulesDisplay ?? string.Empty;

            SyncTexturePickers();
        }
        finally
        {
            suppressUi = false;
        }
    }
}
