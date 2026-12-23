using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using LegendaryExplorer.Dialogs;
using LegendaryExplorer.MainWindow;
using LegendaryExplorer.Misc;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.SharedUI.Bases;
using LegendaryExplorer.SharedUI.Interfaces;
using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorer.Tools.PackageEditor;
using LegendaryExplorer.Tools.TlkManagerNS;
using LegendaryExplorer.UserControls.ExportLoaderControls;
using LegendaryExplorer.UserControls.SharedToolControls;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.ObjectInfo;
using Microsoft.Win32;
using Path = System.IO.Path;
using MessageBox = LegendaryExplorer.SharedUI.ThemedMessageBox;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxImage = System.Windows.MessageBoxImage;
using MessageBoxResult = System.Windows.MessageBoxResult;
using LECTexture2D = LegendaryExplorerCore.Unreal.Classes.Texture2D;
using LEImage = LegendaryExplorerCore.Textures.Image;
using LEPixelFormat = LegendaryExplorerCore.Textures.PixelFormat;
using Texture2DMipInfo = LegendaryExplorerCore.Unreal.Classes.Texture2DMipInfo;

namespace LegendaryExplorer.Tools.SFXGalaxyEditor;

/// <summary>
/// LE2/LE3 editor for the SFXGalaxy object hierarchy stored in the Normandy galaxy map packages.
/// The viewport is intentionally package-data-driven and does not depend on the legacy galaxy map tool.
/// </summary>
public partial class SFXGalaxyEditorWindow : WPFBase, IRecents
{
    private const int MapExtent = 1024;
    private const string LE2GalaxyMapFile = "BioD_Nor_103aGalaxyMap.pcc";
    private const string LE2GalaxyMapObjectsFile = "BioD_Nor_103bGalaxyMapObjs.pcc";
    private const string LE2GalaxyArtFile = "BioA_Nor_103aGalaxyMap.pcc";
    private const string LE3GalaxyMapFile = "BioD_Nor_203aGalaxyMap.pcc";
    private const string LE3CompanionGalaxyMapFile = "BioD_Nor_203CIC.pcc";
    private const string LE3GalaxyArtFile = "BioA_Nor_203aGalaxyMap.pcc";
    private const string GalaxyTexturePath = "BIOA_GalaxyMap_T.galaxy";
    private const string PlanetMeshPath = "BIOA_GalaxyMap_S.Planet";
    private const string CloudMeshPath = "BIOA_GalaxyMap_S.CloudMask";

    private sealed record GalaxyMapPackageSet(MEGame Game, string GalaxyMapFile, string SecondaryFile,
        string GalaxyArtFile, bool SynchronizesSecondary)
    {
        public string GameLabel => Game == MEGame.LE2 ? "LE2" : "LE3";
    }

    private static readonly GalaxyMapPackageSet LE2PackageSet = new(MEGame.LE2, LE2GalaxyMapFile,
        LE2GalaxyMapObjectsFile, LE2GalaxyArtFile, SynchronizesSecondary: false);
    private static readonly GalaxyMapPackageSet LE3PackageSet = new(MEGame.LE3, LE3GalaxyMapFile,
        LE3CompanionGalaxyMapFile, LE3GalaxyArtFile, SynchronizesSecondary: true);

    private const double MarkerDragThreshold = 3.0;

    private static readonly SolidColorBrush GridMajorBrush = CreateFrozenBrush(85, 65, 137, 165);
    private static readonly SolidColorBrush GridMinorBrush = CreateFrozenBrush(38, 91, 139, 158);
    private static readonly SolidColorBrush RelayLineBrush = CreateFrozenBrush(180, 224, 61, 77);
    private static readonly SolidColorBrush AsteroidOrbitBrush = CreateFrozenBrush(175, 194, 169, 121);
    private static readonly SolidColorBrush PlanetOrbitBrush = CreateFrozenBrush(90, 88, 150, 177);
    private static readonly SolidColorBrush MarkerDefaultStrokeBrush = CreateFrozenBrush(210, 22, 91, 118);
    private static readonly SolidColorBrush StarCoronaBrush = CreateFrozenBrush(100, 255, 190, 42);
    private static readonly SolidColorBrush MarkerLabelBackgroundBrush = CreateFrozenBrush(145, 6, 13, 20);
    private static readonly DoubleCollection AsteroidDashArray = CreateFrozenDashArray(1, 3);
    private static readonly DoubleCollection RelayPreviewDashArray = CreateFrozenDashArray(4, 3);
    private static readonly ImageSource SpaceBackgroundImage = CreateSpaceBackgroundImage();
    private static readonly ImageSource CoordinateGridImage = CreateCoordinateGridImage();

    private sealed record MarkerVisual(Canvas Root, Ellipse Body);
    internal sealed record CompanionSyncResult(int ExportCount, IReadOnlyList<string> Warnings);

    private readonly Dictionary<int, SFXGalaxyNode> _nodesByUIndex = [];
    private readonly Dictionary<int, string> _tlkCache = [];
    private readonly Dictionary<SFXGalaxyNode, MarkerVisual> _markerElements = [];
    private readonly Dictionary<SFXGalaxyNode, Point> _visibleCenters = [];
    private readonly Dictionary<string, ImageSource> _backgroundTextureCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(int ClusterUIndex, int TextureUIndex), ImageSource> _clusterBackgroundCache = [];
    private readonly PackageCache _texturePackageCache = new();
    private string _queuedFile;
    private int _queuedExportUIndex;
    private string _queuedExportPath;
    private string _queuedExportClass;
    private bool _handledInitialLoad;
    private bool _suppressPackageRefresh;
    private bool _suppressCanvasRender;
    private bool _suppressPropertyExportRefresh;
    private bool _suppressSearchSelectionNavigation;
    private bool _refreshQueued;
    private bool _isSaving;
    private int _packageLoadGeneration;
    private (int PlanetUIndex, string PropertyName, int MaterialUIndex)? _loadedMaterialPreviewKey;
    private GalaxyMapPackageSet _packageSet;
    private IMEPackage _companionPcc;
    private IMEPackage _supportPcc;
    private bool _companionNeedsFullSync;
    private readonly HashSet<int> _pendingCompanionSyncUIndexes = [];
    private bool _pendingCompanionFullSync;
    private ImageSource _galaxyBackground;
    private string _galaxyArtPackagePath;
    private IMEPackage _galaxyArtPcc;

    private static SolidColorBrush CreateFrozenBrush(byte a, byte r, byte g, byte b)
    {
        SolidColorBrush brush = new(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    private static DoubleCollection CreateFrozenDashArray(params double[] values)
    {
        DoubleCollection collection = new(values);
        collection.Freeze();
        return collection;
    }

    private static ImageSource CreateSpaceBackgroundImage()
    {
        DrawingGroup group = new();
        group.Children.Add(new GeometryDrawing(
            Brushes.Transparent,
            null,
            new RectangleGeometry(new Rect(0, 0, MapExtent, MapExtent))));

        RadialGradientBrush glowBrush = new(Color.FromArgb(70, 24, 83, 113), Color.FromArgb(0, 1, 5, 10));
        glowBrush.Freeze();
        group.Children.Add(new GeometryDrawing(
            glowBrush,
            null,
            new EllipseGeometry(new Point(72 + 440, 72 + 440), 440, 440)));

        Random random = new(203);
        for (int i = 0; i < 180; i++)
        {
            double radius = (random.NextDouble() * 1.8 + 0.5) / 2.0;
            byte alpha = (byte)Math.Clamp(Math.Round((random.NextDouble() * 0.65 + 0.25) * 255), 0, 255);
            Color baseColor = i % 13 == 0 ? Colors.LightSkyBlue : Colors.White;
            SolidColorBrush starBrush = CreateFrozenBrush(alpha, baseColor.R, baseColor.G, baseColor.B);
            double x = random.NextDouble() * MapExtent + radius;
            double y = random.NextDouble() * MapExtent + radius;
            group.Children.Add(new GeometryDrawing(starBrush, null, new EllipseGeometry(new Point(x, y), radius, radius)));
        }

        group.Freeze();
        DrawingImage image = new(group);
        image.Freeze();
        return image;
    }

    private static ImageSource CreateCoordinateGridImage()
    {
        DrawingGroup group = new();
        group.Children.Add(new GeometryDrawing(
            Brushes.Transparent,
            null,
            new RectangleGeometry(new Rect(0, 0, MapExtent, MapExtent))));

        Pen majorPen = new(GridMajorBrush, 1.2);
        majorPen.Freeze();
        Pen minorPen = new(GridMinorBrush, 0.6);
        minorPen.Freeze();

        for (int coordinate = 0; coordinate <= MapExtent; coordinate += 64)
        {
            Pen pen = coordinate % 256 == 0 ? majorPen : minorPen;
            group.Children.Add(new GeometryDrawing(null, pen, new LineGeometry(new Point(coordinate, 0), new Point(coordinate, MapExtent))));
            group.Children.Add(new GeometryDrawing(null, pen, new LineGeometry(new Point(0, coordinate), new Point(MapExtent, coordinate))));
        }

        group.Freeze();
        DrawingImage image = new(group);
        image.Freeze();
        return image;
    }

    public string AuthoritativePackagePath => Pcc?.FilePath ?? string.Empty;
    public string CompanionPackagePath => _companionPcc?.FilePath ?? _supportPcc?.FilePath ?? string.Empty;
    public string SecondaryPackageLabel => _packageSet?.SynchronizesSecondary == true
        ? "Synced companion:"
        : "Map objects:";
    public string GalaxyArtPackagePath => _galaxyArtPackagePath ?? string.Empty;
    public bool SupportsLE3ObjectTypes => Pcc?.Game == MEGame.LE3;

    private string _companionSyncStatus = "Secondary package not loaded.";
    public string CompanionSyncStatus
    {
        get => _companionSyncStatus;
        private set
        {
            if (SetProperty(ref _companionSyncStatus, value))
            {
                UpdateStatus();
            }
        }
    }

    private SFXGalaxyNode _dragNode;
    private Point _dragStart;
    private Point _dragOrigin;
    private bool _dragMoved;
    private SFXGalaxyNode _relaySource;
    private Line _relayPreview;
    private bool _isViewportPanning;
    private Point _viewportPanStart;
    private Point _viewportPanOrigin;
    private double _viewportZoom = 1;
    private double _viewportPanX;
    private double _viewportPanY;

    public ObservableCollectionExtended<SFXGalaxyNode> HierarchyRoots { get; } = [];
    public ObservableCollectionExtended<SFXGalaxyNode> TitleSearchResults { get; } = [];
    public ObservableCollectionExtended<SFXGalaxyNode> DescriptionSearchResults { get; } = [];
    public ObservableCollectionExtended<SFXGalaxyEditableExport> EditableExports { get; } = [];
    public ObservableCollectionExtended<SFXGalaxyPlanetMaterialSlot> PlanetMaterialSlots { get; } = [];

    private SFXGalaxyNode _rootNode;
    private SFXGalaxyNode _currentNode;
    public SFXGalaxyNode CurrentNode
    {
        get => _currentNode;
        private set
        {
            if (SetProperty(ref _currentNode, value))
            {
                OnPropertyChanged(nameof(CurrentViewLabel));
                OnPropertyChanged(nameof(CurrentObjectCountText));
                UpdateStatus();
                BuildBreadcrumbs();
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    private SFXGalaxyNode _selectedNode;
    public SFXGalaxyNode SelectedNode
    {
        get => _selectedNode;
        private set
        {
            SFXGalaxyNode previous = _selectedNode;
            if (SetProperty(ref _selectedNode, value))
            {
                if (!_suppressPropertyExportRefresh)
                {
                    RefreshPropertyExports();
                }
                OnPropertyChanged(nameof(CanOpenPlanetMaterialEditor));
                if (IsPlanetMaterialEditorOpen)
                {
                    if (CanOpenPlanetMaterialEditor)
                    {
                        RefreshPlanetMaterialSlots();
                    }
                    else
                    {
                        ClosePlanetMaterialEditor();
                    }
                }
                UpdateStatus();
                if (!_suppressCanvasRender)
                {
                    UpdateMarkerSelectionVisuals(previous, value);
                }
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public bool CanOpenPlanetMaterialEditor => SelectedNode?.Export is { } export
        && export.IsA("BioPlanet")
        && HasPlanetMaterialReference(export);

    private bool _isPlanetMaterialEditorOpen;
    public bool IsPlanetMaterialEditorOpen
    {
        get => _isPlanetMaterialEditorOpen;
        private set
        {
            if (SetProperty(ref _isPlanetMaterialEditorOpen, value))
            {
                OnPropertyChanged(nameof(PlanetMaterialSplitterWidth));
                OnPropertyChanged(nameof(PlanetMaterialEditorWidth));
            }
        }
    }

    public GridLength PlanetMaterialSplitterWidth => IsPlanetMaterialEditorOpen
        ? new GridLength(5)
        : new GridLength(0);

    public GridLength PlanetMaterialEditorWidth => IsPlanetMaterialEditorOpen
        ? new GridLength(780)
        : new GridLength(0);

    private SFXGalaxyPlanetMaterialSlot _selectedPlanetMaterialSlot;
    public SFXGalaxyPlanetMaterialSlot SelectedPlanetMaterialSlot
    {
        get => _selectedPlanetMaterialSlot;
        set
        {
            if (SetProperty(ref _selectedPlanetMaterialSlot, value) && IsPlanetMaterialEditorOpen)
            {
                LoadSelectedPlanetMaterialPreview();
            }
        }
    }

    private bool _showCoordinateGrid;
    public bool ShowCoordinateGrid
    {
        get => _showCoordinateGrid;
        set
        {
            if (SetProperty(ref _showCoordinateGrid, value))
            {
                RenderCurrentLevel();
            }
        }
    }

    private string _statusText = "Launch the LE1 editor or choose LE2/LE3 highest-mounted galaxy map files to begin.";
    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public string CurrentViewLabel => CurrentNode?.Kind switch
    {
        SFXGalaxyNodeKind.Galaxy => "GALAXY VIEW",
        SFXGalaxyNodeKind.Cluster => "CLUSTER VIEW",
        SFXGalaxyNodeKind.System => "SYSTEM VIEW",
        SFXGalaxyNodeKind.Planet or SFXGalaxyNodeKind.Anomaly => "PLANET VIEW",
        _ => "OBJECT VIEW"
    };

    public string CurrentObjectCountText => CurrentNode is null
        ? string.Empty
        : $"{CurrentNode.Children.Count} {ObjectNoun(CurrentNode.Children.Count)}";

    public ICommand OpenCommand { get; }
    public ICommand SaveCommand { get; }
    public ICommand SaveAsCommand { get; }
    public ICommand BackCommand { get; }
    public ICommand NavigateIntoCommand { get; }
    public ICommand FocusSearchCommand { get; }
    public ICommand DuplicateCommand { get; }
    public ICommand DeleteCommand { get; }

    public string Toolname => "SFXGalaxyEditorLE3";

    public SFXGalaxyEditorWindow() : base("SFXGalaxy Editor")
    {
        OpenCommand = new GenericCommand(OpenPackage);
        SaveCommand = new GenericCommand(SavePackage, CanSavePackageSet);
        SaveAsCommand = new GenericCommand(SavePackageAs, CanSavePackageSet);
        BackCommand = new GenericCommand(NavigateBack, () => CurrentNode?.Parent is not null);
        NavigateIntoCommand = new GenericCommand(NavigateIntoSelected, () => CanEnter(SelectedNode));
        FocusSearchCommand = new GenericCommand(() => TitleSearchBox?.Focus(), () => Pcc is not null);
        DuplicateCommand = new GenericCommand(DuplicateSelected, () => SelectedNode is { Parent: not null, IsImplicitStar: false });
        DeleteCommand = new GenericCommand(DeleteSelected, () => SelectedNode is { Parent: not null, IsImplicitStar: false });

        InitializeComponent();
        PlanetMaterialMeshViewer.RenderGameShader = true;
        PlanetMaterialMeshViewer.SaveLiveMaterialToCurrentOverride = SavePlanetMaterialToCurrent;
        PlanetMaterialMeshViewer.SaveLiveMaterialAsNewOverride = SavePlanetMaterialAsNew;
        PlanetMaterialMeshViewer.RandomizeLiveMaterialScalarsOverride = RandomizePlanetMaterialScalars;
        PlanetMaterialMeshViewer.RandomizeLiveMaterialVectorsOverride = RandomizePlanetMaterialVectors;
        PlanetMaterialMeshViewer.ShowLiveMaterialRandomizationControls = true;
        PlanetMaterialMeshViewer.LiveMaterialSaveCurrentLabel = "Overwrite MIC";
        PlanetMaterialMeshViewer.LiveMaterialSaveAsNewLabel = "Create new MIC...";
        PlanetMaterialMeshViewer.LiveMaterialSaveHelpText =
            "Overwrite updates the referenced MIC everywhere it is shared. Create new makes a named MIC for only this planet layer and repoints the BioPlanet property.";
        TitleSearchResultsList.ItemsSource = TitleSearchResults;
        DescriptionSearchResultsList.ItemsSource = DescriptionSearchResults;
        RecentsController.InitRecentControl(Toolname, Recents_MenuItem, LoadFile);
    }

    public SFXGalaxyEditorWindow(ExportEntry export) : this()
    {
        _queuedFile = export.FileRef.FilePath;
        _queuedExportUIndex = export.UIndex;
        _queuedExportPath = export.InstancedFullPath;
        _queuedExportClass = export.ClassName;
    }

    public static bool CanOpenExport(ExportEntry export) =>
        TryGetGalaxyObject(export, out _) && export.Game is MEGame.LE2 or MEGame.LE3;

    private bool CanSavePackageSet() => !_isSaving && Pcc is not null && _packageSet is not null
        && (_packageSet.SynchronizesSecondary ? _companionPcc is not null : _supportPcc is not null);

    public static bool TryGetGalaxyObject(ExportEntry export, [NotNullWhen(true)] out ExportEntry galaxyObject)
    {
        for (ExportEntry current = export; current is not null; current = current.Parent as ExportEntry)
        {
            if (current.ClassName == "SFXGalaxy" || current.IsA("SFXGalaxyMapObject"))
            {
                galaxyObject = current;
                return true;
            }
        }

        galaxyObject = null;
        return false;
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        if (_handledInitialLoad)
        {
            return;
        }
        _handledInitialLoad = true;

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (!string.IsNullOrWhiteSpace(_queuedFile))
            {
                string file = _queuedFile;
                int exportIndex = _queuedExportUIndex;
                string exportPath = _queuedExportPath;
                string exportClass = _queuedExportClass;
                _queuedFile = null;
                _queuedExportUIndex = 0;
                _queuedExportPath = null;
                _queuedExportClass = null;
                LoadFile(file);
                SFXGalaxyNode node = null;
                if (!string.IsNullOrWhiteSpace(exportPath))
                {
                    node = _nodesByUIndex.Values.FirstOrDefault(candidate =>
                        candidate.Export.ClassName.CaseInsensitiveEquals(exportClass)
                        && candidate.Export.InstancedFullPath.CaseInsensitiveEquals(exportPath));
                }
                if (node is null && Pcc is not null
                    && string.Equals(Pcc.FilePath, file, StringComparison.OrdinalIgnoreCase))
                {
                    node = _nodesByUIndex.GetValueOrDefault(exportIndex);
                }
                if (node is not null)
                {
                    NavigateToSearchResult(node);
                }
                Activate();
                return;
            }

            Activate();
        }));
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_isSaving)
        {
            MessageBox.Show(this, "A galaxy map save operation is currently in progress. Wait for it to finish before closing.",
                "SFXGalaxy Editor", MessageBoxButton.OK, MessageBoxImage.Information);
            LEXMainWindow.IsAllowedToClose = false;
            e.Cancel = true;
            return;
        }

        if (_companionPcc is { IsModified: true } && (Pcc?.IsModified != true || Pcc.Users.Count > 1))
        {
            this.RestoreAndBringToFront();
            if (MessageBox.Show(this,
                    $"{Path.GetFileName(_companionPcc.FilePath)} has unsaved synchronized changes. Close without saving the package pair?",
                    "Unsaved galaxy map changes", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            {
                LEXMainWindow.IsAllowedToClose = false;
                e.Cancel = true;
                return;
            }
        }

        base.OnClosing(e);
        if (e.Cancel)
        {
            return;
        }

        RecentsController?.Dispose();
        PlanetMaterialMeshViewer?.Dispose();
        PropertiesInterpreter?.Dispose();
        MetadataLoader?.Dispose();
        ResetLoadedState(updateUi: false);
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled)
        {
            return;
        }

        if (e.Key == Key.Escape)
        {
            if (_relaySource is not null)
            {
                CancelRelayDrag();
                e.Handled = true;
                return;
            }
            if (_dragNode is not null)
            {
                CancelMarkerDrag();
                e.Handled = true;
                return;
            }
        }

        if (Keyboard.Modifiers != ModifierKeys.None
            || IsTextInputElement(e.OriginalSource as DependencyObject)
            || IsTextInputElement(Keyboard.FocusedElement as DependencyObject))
        {
            return;
        }

        if (e.Key == Key.Delete && DeleteCommand.CanExecute(null))
        {
            DeleteCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Back && BackCommand.CanExecute(null))
        {
            BackCommand.Execute(null);
            e.Handled = true;
        }
    }

    private static bool IsTextInputElement(DependencyObject element)
    {
        for (DependencyObject current = element; current is not null; current = GetParentObject(current))
        {
            if (current is TextBoxBase or PasswordBox)
            {
                return true;
            }
            if (current is ComboBox { IsEditable: true })
            {
                return true;
            }
        }
        return false;
    }

    private static DependencyObject GetParentObject(DependencyObject child) => child switch
    {
        Visual or System.Windows.Media.Media3D.Visual3D => VisualTreeHelper.GetParent(child),
        FrameworkContentElement contentElement => contentElement.Parent,
        _ => null
    };

    private bool ConfirmDiscardUnsavedChanges()
    {
        bool pccUnsaved = Pcc is { IsModified: true } && Pcc.Users.Count == 1;
        bool companionUnsaved = _companionPcc is { IsModified: true };
        if (!pccUnsaved && !companionUnsaved)
        {
            return true;
        }

        string message = pccUnsaved && companionUnsaved
            ? $"{Path.GetFileName(Pcc.FilePath)} and {Path.GetFileName(_companionPcc.FilePath)} have unsaved changes. Discard them and open another package set?"
            : pccUnsaved
                ? $"{Path.GetFileName(Pcc.FilePath)} has unsaved changes. Discard them and open another package set?"
                : $"{Path.GetFileName(_companionPcc.FilePath)} has unsaved synchronized changes. Discard them and open another package set?";
        return MessageBox.Show(this, message, "Unsaved galaxy map changes",
            MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;
    }

    private void ResetLoadedState(bool updateUi = true)
    {
        _packageLoadGeneration++;
        CancelRelayDrag();
        CancelMarkerDrag();
        EndViewportPan();
        PropertiesInterpreter?.UnloadExport();
        MetadataLoader?.UnloadExport();
        UnloadVisualAssets();
        UnloadSecondaryPackages();
        UnLoadMEPackage();

        _rootNode = null;
        _nodesByUIndex.Clear();
        _tlkCache.Clear();
        _markerElements.Clear();
        _visibleCenters.Clear();
        HierarchyRoots.ClearEx();
        TitleSearchResults.ClearEx();
        DescriptionSearchResults.ClearEx();
        EditableExports.ClearEx();

        if (updateUi)
        {
            _suppressCanvasRender = true;
            try
            {
                CurrentNode = null;
                SelectedNode = null;
            }
            finally
            {
                _suppressCanvasRender = false;
            }
            ClearSearchBoxes();
            MapCanvas?.Children.Clear();
            Title = string.Empty;
            OnPropertyChanged(nameof(Pcc));
            OnPropertyChanged(nameof(AuthoritativePackagePath));
            OnPropertyChanged(nameof(CompanionPackagePath));
            OnPropertyChanged(nameof(SecondaryPackageLabel));
            OnPropertyChanged(nameof(GalaxyArtPackagePath));
            OnPropertyChanged(nameof(SupportsLE3ObjectTypes));
            UpdateStatus();
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private void ClearSearchBoxes()
    {
        if (TitleSearchBox is not null && !string.IsNullOrEmpty(TitleSearchBox.Text))
        {
            TitleSearchBox.Text = string.Empty;
        }
        if (DescriptionSearchBox is not null && !string.IsNullOrEmpty(DescriptionSearchBox.Text))
        {
            DescriptionSearchBox.Text = string.Empty;
        }
        TitleSearchResults.ClearEx();
        DescriptionSearchResults.ClearEx();
        if (TitleSearchResultsList is not null)
        {
            TitleSearchResultsList.Visibility = Visibility.Collapsed;
        }
        if (DescriptionSearchResultsList is not null)
        {
            DescriptionSearchResultsList.Visibility = Visibility.Collapsed;
        }
    }

    private void OpenPackage()
    {
        OpenFileDialog dialog = AppDirectories.GetOpenPackageDialog();
        if (DirectoryMemory.ShowDialog(dialog) == true)
        {
            LoadFile(dialog.FileName);
        }
    }

    private void OpenLE1GalaxyMapEditor_Click(object sender, RoutedEventArgs e)
    {
        global::LegendaryExplorer.ToolSet.OpenLE1GalaxyMapEditor();
    }

    private void OpenHighestMountedLE2_Click(object sender, RoutedEventArgs e)
    {
        OpenHighestMountedGalaxyMap(MEGame.LE2, showErrors: true);
    }

    private void OpenHighestMountedLE3_Click(object sender, RoutedEventArgs e)
    {
        OpenHighestMountedGalaxyMap(MEGame.LE3, showErrors: true);
    }

    private void OpenHighestMountedGalaxyMap(MEGame game, bool showErrors)
    {
        if (TryResolveHighestMountedPackageSet(game, showErrors, out GalaxyMapPackageSet packageSet,
                out string galaxyMapPath, out string secondaryPath, out string galaxyArtPath))
        {
            LoadPackageSet(packageSet, galaxyMapPath, secondaryPath, galaxyArtPath);
        }
    }

    private bool TryResolveHighestMountedPackageSet(MEGame game, bool showErrors,
        out GalaxyMapPackageSet packageSet, out string galaxyMapPath, out string secondaryPath,
        out string galaxyArtPath)
    {
        packageSet = game switch
        {
            MEGame.LE2 => LE2PackageSet,
            MEGame.LE3 => LE3PackageSet,
            _ => null
        };
        galaxyMapPath = null;
        secondaryPath = null;
        galaxyArtPath = null;
        if (packageSet is null)
        {
            if (showErrors)
            {
                string hint = game == MEGame.LE1
                    ? " Use File > Open LE1 Galaxy Map Editor for LE1 galaxy maps."
                    : string.Empty;
                MessageBox.Show(this,
                    $"SFXGalaxy Editor supports LE2 and LE3 packages only (selected package is {game}).{hint}",
                    "SFXGalaxy Editor", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            return false;
        }
        if (string.IsNullOrWhiteSpace(MEDirectories.GetDefaultGamePath(game)))
        {
            if (showErrors)
            {
                MessageBox.Show(this,
                    $"Configure your Legendary Edition installation path before opening the highest-mounted {packageSet.GameLabel} galaxy map.",
                    "SFXGalaxy Editor", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            return false;
        }

        bool foundGalaxyMap = MELoadedFiles.TryGetHighestMountedFile(game, packageSet.GalaxyMapFile, out galaxyMapPath);
        bool foundSecondary = MELoadedFiles.TryGetHighestMountedFile(game, packageSet.SecondaryFile, out secondaryPath);
        bool foundGalaxyArt = MELoadedFiles.TryGetHighestMountedFile(game, packageSet.GalaxyArtFile, out galaxyArtPath);
        if (!foundGalaxyMap || !foundSecondary || !foundGalaxyArt)
        {
            if (showErrors)
            {
                string missing = string.Join(" and ", new[]
                {
                    foundGalaxyMap ? null : packageSet.GalaxyMapFile,
                    foundSecondary ? null : packageSet.SecondaryFile,
                    foundGalaxyArt ? null : packageSet.GalaxyArtFile
                }.Where(name => name is not null));
                MessageBox.Show(this, $"Could not locate the highest-mounted {missing} in the configured {packageSet.GameLabel} installation.",
                    "SFXGalaxy Editor", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            return false;
        }
        return true;
    }

    public void LoadFile(string fileName)
    {
        try
        {
            using IMEPackage selectedPackage = MEPackageHandler.QuickOpenMEPackage(fileName);
            OpenHighestMountedGalaxyMap(selectedPackage.Game, showErrors: true);
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, $"Unable to determine the game for the selected package:\n\n{exception.Message}",
                "SFXGalaxy Editor", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void LoadPackageSet(GalaxyMapPackageSet packageSet, string galaxyMapPath, string secondaryPath,
        string galaxyArtPath)
    {
        if (_isSaving)
        {
            MessageBox.Show(this, "Wait for the current save operation to finish before opening another package set.",
                "SFXGalaxy Editor", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (!ConfirmDiscardUnsavedChanges())
        {
            return;
        }

        _packageLoadGeneration++;
        try
        {
            CancelRelayDrag();
            CancelMarkerDrag();
            EndViewportPan();
            PropertiesInterpreter.UnloadExport();
            MetadataLoader.UnloadExport();
            UnloadVisualAssets();
            UnloadSecondaryPackages();
            ClearSearchBoxes();
            LoadMEPackage(galaxyMapPath);

            if (Pcc.Game != packageSet.Game)
            {
                throw new InvalidDataException($"{packageSet.GalaxyMapFile} is not a {packageSet.GameLabel} package.");
            }

            ExportEntry galaxy = GetGalaxyRoot(Pcc);
            if (galaxy is null)
            {
                throw new InvalidDataException($"{packageSet.GalaxyMapFile} does not contain an SFXGalaxy instance.");
            }

            if (packageSet.SynchronizesSecondary)
            {
                _companionPcc = MEPackageHandler.OpenMEPackage(secondaryPath);
                if (_companionPcc.Game != packageSet.Game || GetGalaxyRoot(_companionPcc) is null)
                {
                    throw new InvalidDataException($"{packageSet.SecondaryFile} does not contain a compatible {packageSet.GameLabel} SFXGalaxy instance.");
                }
            }
            else
            {
                _supportPcc = MEPackageHandler.OpenMEPackage(secondaryPath);
                if (_supportPcc.Game != packageSet.Game)
                {
                    throw new InvalidDataException($"{packageSet.SecondaryFile} is not a {packageSet.GameLabel} package.");
                }
            }

            _packageSet = packageSet;
            LoadGalaxyBackground(galaxyArtPath);
            RebuildHierarchy(galaxy.UIndex, galaxy.UIndex);
            ResetViewportTransform();
            if (packageSet.SynchronizesSecondary)
            {
                _companionNeedsFullSync = true;
                (int sourceCount, int companionCount, int differences) = CompareGalaxyStructure(Pcc, _companionPcc);
                CompanionSyncStatus = differences == 0
                    ? $"Both galaxy hierarchies loaded ({sourceCount} exports). Changes are mirrored from {packageSet.GalaxyMapFile}."
                    : $"Loaded with {differences} structural differences ({sourceCount} map / {companionCount} companion exports). The next edit will port the authoritative hierarchy.";
            }
            else
            {
                CompanionSyncStatus = $"Loaded required map object package {packageSet.SecondaryFile}.";
            }
            // Match Level Editor: keep the exact loaded package path visible in the window title.
            Title = $"{packageSet.GameLabel} — {Pcc.FilePath}";
            RecentsController.AddRecent(galaxyMapPath, false, Pcc.Game);
            RecentsController.SaveRecentList(true);
            OnPropertyChanged(nameof(Pcc));
            OnPropertyChanged(nameof(AuthoritativePackagePath));
            OnPropertyChanged(nameof(CompanionPackagePath));
            OnPropertyChanged(nameof(SecondaryPackageLabel));
            OnPropertyChanged(nameof(GalaxyArtPackagePath));
            OnPropertyChanged(nameof(SupportsLE3ObjectTypes));
            UpdateStatus();
            CommandManager.InvalidateRequerySuggested();
        }
        catch (Exception exception)
        {
            ResetLoadedState();
            MessageBox.Show(this, $"Unable to open the galaxy map package set:\n\n{exception.Message}",
                "SFXGalaxy Editor", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void SavePackage()
    {
        if (!CanSavePackageSet())
        {
            return;
        }

        _isSaving = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            // The authoritative hierarchy is always persisted first. LE3 then mirrors it into 203CIC;
            // LE2's 103b package is a read-only support level and has no SFXGalaxy hierarchy to mirror.
            IMEPackage authoritativePcc = Pcc;
            GalaxyMapPackageSet packageSet = _packageSet;
            IMEPackage companionPcc = _companionPcc;
            if (!await authoritativePcc.SaveWithMountWarningAsync(this)) return;
            if (!ReferenceEquals(Pcc, authoritativePcc) || !ReferenceEquals(_packageSet, packageSet))
            {
                return;
            }
            if (packageSet.SynchronizesSecondary)
            {
                if (companionPcc is null || !SynchronizeCompanionFromAuthoritative(fullHierarchy: true, changedExports: null, showErrors: true))
                {
                    return;
                }
                if (!await companionPcc.SaveWithMountWarningAsync(this)) return;
                if (!ReferenceEquals(Pcc, authoritativePcc))
                {
                    return;
                }
                CompanionSyncStatus = "Both highest-mounted galaxy map packages are synchronized and saved.";
            }
            else
            {
                CompanionSyncStatus = $"Saved {packageSet.GalaxyMapFile}; required map object package {packageSet.SecondaryFile} remains loaded.";
            }
            UpdateStatus();
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, $"Unable to save the galaxy map package set:\n\n{exception.Message}",
                "SFXGalaxy Editor", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _isSaving = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private async void SavePackageAs()
    {
        if (!CanSavePackageSet())
        {
            return;
        }

        SaveFileDialog dialog = new()
        {
            Filter = "Unreal package|*.pcc;*.upk;*.u|All files|*.*",
            FileName = Path.GetFileName(Pcc.FilePath)
        };
        if (DirectoryMemory.ShowDialog(dialog) == true)
        {
            if (_packageSet.SynchronizesSecondary)
            {
                string companionPathCheck = Path.Combine(Path.GetDirectoryName(dialog.FileName)!, _packageSet.SecondaryFile);
                if (string.Equals(Path.GetFullPath(dialog.FileName), Path.GetFullPath(companionPathCheck), StringComparison.OrdinalIgnoreCase))
                {
                    MessageBox.Show(this,
                        $"Choose a file name other than {_packageSet.SecondaryFile} so the authoritative galaxy map does not overwrite the synchronized companion package.",
                        "SFXGalaxy Editor", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
            }

            _isSaving = true;
            CommandManager.InvalidateRequerySuggested();
            try
            {
                IMEPackage authoritativePcc = Pcc;
                GalaxyMapPackageSet packageSet = _packageSet;
                IMEPackage companionPcc = _companionPcc;
                if (!await authoritativePcc.SaveWithMountWarningAsync(this, dialog.FileName)) return;
                if (!ReferenceEquals(Pcc, authoritativePcc) || !ReferenceEquals(_packageSet, packageSet))
                {
                    return;
                }
                if (packageSet.SynchronizesSecondary)
                {
                    string companionSavePath = Path.Combine(Path.GetDirectoryName(dialog.FileName)!, packageSet.SecondaryFile);
                    if (companionPcc is null || !SynchronizeCompanionFromAuthoritative(fullHierarchy: true, changedExports: null, showErrors: true))
                    {
                        return;
                    }
                    if (!await companionPcc.SaveWithMountWarningAsync(this, companionSavePath)) return;
                    if (!ReferenceEquals(Pcc, authoritativePcc))
                    {
                        return;
                    }
                    CompanionSyncStatus = "Both galaxy map packages were synchronized and saved to the selected folder.";
                }
                else
                {
                    CompanionSyncStatus = $"Saved {packageSet.GalaxyMapFile} to the selected path; {packageSet.SecondaryFile} remains loaded as support data.";
                }
                Title = $"{packageSet.GameLabel} — {Pcc.FilePath}";
                OnPropertyChanged(nameof(Pcc));
                OnPropertyChanged(nameof(AuthoritativePackagePath));
                OnPropertyChanged(nameof(CompanionPackagePath));
                UpdateStatus();
            }
            catch (Exception exception)
            {
                MessageBox.Show(this, $"Unable to save the galaxy map package set:\n\n{exception.Message}",
                    "SFXGalaxy Editor", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _isSaving = false;
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    private static ExportEntry GetGalaxyRoot(IMEPackage package) => package?.Exports
        .FirstOrDefault(export => export.ClassName == "SFXGalaxy" && !export.IsDefaultObject && !export.IsTrash())
        ?? package?.Exports.FirstOrDefault(export => export.IsA("SFXGalaxy") && !export.IsDefaultObject && !export.IsTrash());

    private static List<ExportEntry> GetGalaxyExports(ExportEntry galaxy) =>
        [galaxy, .. galaxy.GetAllDescendants().OfType<ExportEntry>().Where(export => !export.IsTrash())];

    private static string GalaxySyncKey(ExportEntry export) => $"{export.ClassName}|{export.InstancedFullPath}";

    private static (int SourceCount, int CompanionCount, int Differences) CompareGalaxyStructure(
        IMEPackage sourcePackage, IMEPackage companionPackage)
    {
        ExportEntry sourceGalaxy = GetGalaxyRoot(sourcePackage);
        ExportEntry companionGalaxy = GetGalaxyRoot(companionPackage);
        HashSet<string> sourceKeys = GetGalaxyExports(sourceGalaxy).Select(GalaxySyncKey)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        HashSet<string> companionKeys = GetGalaxyExports(companionGalaxy).Select(GalaxySyncKey)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        int differences = sourceKeys.Count(key => !companionKeys.Contains(key))
                          + companionKeys.Count(key => !sourceKeys.Contains(key));
        return (sourceKeys.Count, companionKeys.Count, differences);
    }

    private void UnloadSecondaryPackages()
    {
        _companionPcc?.Release();
        _companionPcc = null;
        _supportPcc?.Release();
        _supportPcc = null;
        _companionNeedsFullSync = false;
        _pendingCompanionSyncUIndexes.Clear();
        _pendingCompanionFullSync = false;
        _packageSet = null;
        OnPropertyChanged(nameof(CompanionPackagePath));
        OnPropertyChanged(nameof(SecondaryPackageLabel));
        OnPropertyChanged(nameof(SupportsLE3ObjectTypes));
        CompanionSyncStatus = "Secondary package not loaded.";
    }

    private void LoadGalaxyBackground(string galaxyArtPath)
    {
        _galaxyArtPackagePath = galaxyArtPath;
        OnPropertyChanged(nameof(GalaxyArtPackagePath));
        _galaxyArtPcc = MEPackageHandler.OpenMEPackage(galaxyArtPath);
        if (_galaxyArtPcc.Game != _packageSet.Game)
        {
            throw new InvalidDataException($"{_packageSet.GalaxyArtFile} is not a {_packageSet.GameLabel} package.");
        }
        ExportEntry galaxyTexture = _galaxyArtPcc.FindExport(GalaxyTexturePath, "Texture2D")
            ?? throw new InvalidDataException($"{_packageSet.GalaxyArtFile} does not contain {GalaxyTexturePath}.");
        _galaxyBackground = DecodeBackgroundTexture(galaxyTexture)
            ?? throw new InvalidDataException($"Could not decode {GalaxyTexturePath} from {_packageSet.GalaxyArtFile}.");
    }

    private void UnloadVisualAssets()
    {
        ClosePlanetMaterialEditor();
        _galaxyArtPcc?.Release();
        _galaxyArtPcc = null;
        _galaxyBackground = null;
        _galaxyArtPackagePath = null;
        _backgroundTextureCache.Clear();
        _clusterBackgroundCache.Clear();
        _texturePackageCache.ReleasePackages();
        OnPropertyChanged(nameof(GalaxyArtPackagePath));
    }

    private ImageSource DecodeBackgroundTexture(ExportEntry textureExport, bool ignoreTextureAlpha = false)
    {
        if (textureExport is null || !textureExport.IsA("Texture2D"))
        {
            return null;
        }

        string cacheKey = $"{textureExport.FileRef.FilePath}|{textureExport.UIndex}|{textureExport.DataSize}|{textureExport.DataOffset}|opaque={ignoreTextureAlpha}";
        if (_backgroundTextureCache.TryGetValue(cacheKey, out ImageSource cached))
        {
            return cached;
        }

        try
        {
            LECTexture2D texture = new(textureExport);
            Texture2DMipInfo mip = texture.Mips
                .Where(candidate => candidate.storageType != StorageTypes.empty
                                    && candidate.width <= MapExtent && candidate.height <= MapExtent)
                .OrderByDescending(candidate => (long)candidate.width * candidate.height)
                .FirstOrDefault() ?? texture.GetTopMip();
            if (mip is null)
            {
                return null;
            }

            BitmapSource bitmap;
            try
            {
                bitmap = DecodeBackgroundMipToBitmap(texture, mip, ignoreTextureAlpha);
            }
            catch (FileNotFoundException)
            {
                Texture2DMipInfo packageMip = texture.Mips
                    .Where(candidate => candidate.storageType is StorageTypes.pccUnc or StorageTypes.pccLZO
                        or StorageTypes.pccZlib or StorageTypes.pccOodle)
                    .OrderByDescending(candidate => (long)candidate.width * candidate.height)
                    .FirstOrDefault();
                if (packageMip is null || ReferenceEquals(packageMip, mip))
                {
                    throw;
                }
                bitmap = DecodeBackgroundMipToBitmap(texture, packageMip, ignoreTextureAlpha);
            }

            if (bitmap is null)
            {
                return null;
            }

            _backgroundTextureCache[cacheKey] = bitmap;
            return bitmap;
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"Could not decode galaxy map texture {textureExport.InstancedFullPath}: {exception}");
            return null;
        }
    }

    private static BitmapSource DecodeBackgroundMipToBitmap(LECTexture2D texture, Texture2DMipInfo mip, bool ignoreTextureAlpha)
    {
        LEPixelFormat format = LEImage.getPixelFormatType(texture.TextureFormat);
        byte[] encoded = LECTexture2D.GetTextureData(mip, texture.Export.Game);
        int width = mip.width;
        int height = mip.height;
        byte[] bgra = LEImage.convertRawToARGB(encoded, ref width, ref height, format, clearAlpha: ignoreTextureAlpha);
        if (width <= 0 || height <= 0 || bgra is null || bgra.Length < width * height * 4)
        {
            return null;
        }

        BitmapSource bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, bgra, width * 4);
        bitmap.Freeze();
        return bitmap;
    }

    private bool SynchronizeCompanionFromAuthoritative(bool fullHierarchy,
        IEnumerable<ExportEntry> changedExports, bool showErrors, bool includeExplicitExternalExports = false)
    {
        if (Pcc is null)
        {
            return false;
        }
        if (_packageSet?.SynchronizesSecondary != true)
        {
            return true;
        }
        if (_companionPcc is null)
        {
            return false;
        }

        try
        {
            fullHierarchy |= _companionNeedsFullSync;
            using PackageCache syncCache = new();
            CompanionSyncResult result = SynchronizeCompanionPackages(
                Pcc,
                _companionPcc,
                fullHierarchy,
                changedExports,
                includeExplicitExternalExports,
                syncCache);

            int warningCount = result.Warnings.Count;
            _companionNeedsFullSync = warningCount > 0;
            CompanionSyncStatus = warningCount == 0
                ? $"Synchronized {result.ExportCount} exports from {_packageSet.GalaxyMapFile} to {_packageSet.SecondaryFile}."
                : $"Synchronized with {warningCount} relinker warnings; save will retry a full synchronization.";
            if (warningCount > 0 && showErrors)
            {
                string preview = string.Join(Environment.NewLine, result.Warnings.Take(10));
                string extra = warningCount > 10 ? $"{Environment.NewLine}...and {warningCount - 10} more warnings." : string.Empty;
                MessageBox.Show(this,
                    $"{_packageSet.GalaxyMapFile} was updated, but synchronizing {_packageSet.SecondaryFile} reported {warningCount} relinker warnings and was not saved:\n\n{preview}{extra}",
                    "Galaxy map synchronization", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            return warningCount == 0;
        }
        catch (Exception exception)
        {
            _companionNeedsFullSync = true;
            CompanionSyncStatus = $"Companion synchronization failed: {exception.Message}";
            if (showErrors)
            {
                MessageBox.Show(this,
                    $"{_packageSet.GalaxyMapFile} remains the authoritative edited package, but its changes could not be ported to {_packageSet.SecondaryFile}:\n\n{exception.Message}",
                    "Galaxy map synchronization", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            return false;
        }
    }

    internal static CompanionSyncResult SynchronizeCompanionPackages(
        IMEPackage sourcePackage,
        IMEPackage companionPackage,
        bool fullHierarchy,
        IEnumerable<ExportEntry> changedExports,
        bool includeExplicitExternalExports = false,
        PackageCache cache = null)
    {
        ExportEntry sourceGalaxy = GetGalaxyRoot(sourcePackage)
            ?? throw new InvalidDataException($"{Path.GetFileName(sourcePackage.FilePath)} no longer contains SFXGalaxy.");
        ExportEntry companionGalaxy = GetGalaxyRoot(companionPackage)
            ?? throw new InvalidDataException($"{Path.GetFileName(companionPackage.FilePath)} no longer contains SFXGalaxy.");

        List<ExportEntry> sourcesToPort;
        if (fullHierarchy)
        {
            sourcesToPort = PrepareFullGalaxySync(sourceGalaxy, companionGalaxy);
        }
        else
        {
            string galaxyPathPrefix = $"{sourceGalaxy.InstancedFullPath}.";
            sourcesToPort = changedExports?.Where(export => export is not null && !export.IsTrash()
                    && (includeExplicitExternalExports || export == sourceGalaxy
                        || export.InstancedFullPath.StartsWith(galaxyPathPrefix, StringComparison.OrdinalIgnoreCase)))
                .DistinctBy(export => export.UIndex).ToList() ?? [];
            if (sourcesToPort.Count == 0)
            {
                return new CompanionSyncResult(0, []);
            }
        }

        // Order ancestors before descendants so parent exports are always mapped/imported first.
        sourcesToPort = sourcesToPort
            .OrderBy(GetExportDepth)
            .ThenBy(export => export.UIndex)
            .ToList();

        RelinkerOptionsPackage relinkerOptions = new(cache)
        {
            ImportExportDependencies = true
        };
        List<string> portErrors = [];
        relinkerOptions.ErrorOccurredCallback = portErrors.Add;
        AddExistingCompanionMappings(sourcePackage, companionPackage, relinkerOptions, sourcesToPort);
        Dictionary<string, ExportEntry> companionByKey = companionPackage.Exports
            .Where(export => !export.IsTrash())
            .GroupBy(GalaxySyncKey, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

        if (!fullHierarchy && !includeExplicitExternalExports
            && sourcesToPort.Any(source => !companionByKey.ContainsKey(GalaxySyncKey(source))))
        {
            return SynchronizeCompanionPackages(sourcePackage, companionPackage, fullHierarchy: true,
                changedExports: null, includeExplicitExternalExports: false, cache: cache);
        }

        HashSet<int> newlyImportedSourceUIndexes = [];
        foreach (ExportEntry source in sourcesToPort)
        {
            ExportEntry target = EnsureCompanionExport(source, companionPackage, companionByKey, relinkerOptions,
                newlyImportedSourceUIndexes);
            relinkerOptions.CrossPackageMap[source] = target;
            relinkerOptions.RelinkMapEntriesToSkip.Remove(source);
        }

        // Copy through LegendaryExplorerCore's existing export serializer for pre-existing exports.
        // Freshly imported exports were already copied by EntryImporter.ImportExport.
        foreach (ExportEntry source in sourcesToPort)
        {
            if (newlyImportedSourceUIndexes.Contains(source.UIndex))
            {
                continue;
            }
            if (relinkerOptions.CrossPackageMap[source] is not ExportEntry target
                || !EntryImporter.ReplaceExportDataWithAnother(source, target, relinkerOptions))
            {
                throw new InvalidDataException($"Could not serialize {source.InstancedFullPath} into {Path.GetFileName(companionPackage.FilePath)}.");
            }
        }

        Relinker.RelinkAll(relinkerOptions);
        if (portErrors.Count > 0)
        {
            throw new InvalidDataException(string.Join(Environment.NewLine, portErrors));
        }

        List<string> warnings = relinkerOptions.RelinkReport.Select(entry => entry.Message).ToList();
        return new CompanionSyncResult(sourcesToPort.Count, warnings);
    }

    private static ExportEntry EnsureCompanionExport(
        ExportEntry source,
        IMEPackage companionPackage,
        Dictionary<string, ExportEntry> companionByKey,
        RelinkerOptionsPackage relinkerOptions,
        HashSet<int> newlyImportedSourceUIndexes)
    {
        string key = GalaxySyncKey(source);
        if (companionByKey.TryGetValue(key, out ExportEntry existing))
        {
            return existing;
        }

        int targetParentUIndex = 0;
        if (source.Parent is ExportEntry sourceParent)
        {
            if (sourceParent.IsTrash())
            {
                throw new InvalidDataException($"Cannot port trashed export {source.InstancedFullPath}.");
            }
            if (!relinkerOptions.CrossPackageMap.TryGetValue(sourceParent, out IEntry targetParent))
            {
                targetParent = EnsureCompanionExport(sourceParent, companionPackage, companionByKey,
                    relinkerOptions, newlyImportedSourceUIndexes);
                relinkerOptions.CrossPackageMap[sourceParent] = targetParent;
            }
            targetParentUIndex = targetParent.UIndex;
        }
        else if (source.Parent is ImportEntry sourceImportParent)
        {
            IEntry targetParent = relinkerOptions.CrossPackageMap.TryGetValue(sourceImportParent, out IEntry mapped)
                ? mapped
                : EntryImporter.GetOrAddCrossImportOrPackage(sourceImportParent.InstancedFullPath,
                    source.FileRef, companionPackage, rop: relinkerOptions);
            if (targetParent is null)
            {
                throw new InvalidDataException($"Could not resolve the companion parent for {source.InstancedFullPath}.");
            }
            relinkerOptions.CrossPackageMap[sourceImportParent] = targetParent;
            targetParentUIndex = targetParent.UIndex;
        }

        ExportEntry target = EntryImporter.ImportExport(companionPackage, source, targetParentUIndex, relinkerOptions) as ExportEntry
                             ?? throw new InvalidDataException($"Could not port {source.InstancedFullPath} into {Path.GetFileName(companionPackage.FilePath)}.");
        companionByKey[key] = target;
        newlyImportedSourceUIndexes.Add(source.UIndex);
        return target;
    }

    private static int GetExportDepth(IEntry entry)
    {
        int depth = 0;
        for (IEntry current = entry?.Parent; current is not null; current = current.Parent)
        {
            depth++;
        }
        return depth;
    }

    private static void AddExistingCompanionMappings(
        IMEPackage sourcePackage,
        IMEPackage companionPackage,
        RelinkerOptionsPackage relinkerOptions,
        IReadOnlyCollection<ExportEntry> sourcesToPort)
    {
        HashSet<int> portUIndexes = sourcesToPort.Select(export => export.UIndex).ToHashSet();
        Dictionary<string, IEntry> companionEntries = companionPackage.Exports
            .Where(export => !export.IsTrash())
            .Cast<IEntry>()
            .Concat(companionPackage.Imports.Where(import => !import.IsTrash()))
            .GroupBy(EntrySyncKey, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        foreach (IEntry sourceEntry in sourcePackage.Exports.Where(export => !export.IsTrash()).Cast<IEntry>()
                     .Concat(sourcePackage.Imports.Where(import => !import.IsTrash())))
        {
            if (sourceEntry is ExportEntry sourceExport && portUIndexes.Contains(sourceExport.UIndex))
            {
                continue;
            }
            if (companionEntries.TryGetValue(EntrySyncKey(sourceEntry), out IEntry companionEntry))
            {
                relinkerOptions.CrossPackageMap[sourceEntry] = companionEntry;
                relinkerOptions.RelinkMapEntriesToSkip.Add(sourceEntry);
            }
        }
    }

    private static string EntrySyncKey(IEntry entry) => $"{entry.ClassName}|{entry.InstancedFullPath}";

    internal static List<ExportEntry> PrepareFullGalaxySync(ExportEntry sourceGalaxy, ExportEntry companionGalaxy)
    {
        List<ExportEntry> sourceExports = GetGalaxyExports(sourceGalaxy);
        // Retail BioPlanet MICs are referenced by the hierarchy but are not consistently outered
        // beneath SFXGalaxy. Include those exports in every full two-package synchronization.
        // Collect materials before appending them to the hierarchy being enumerated.
        List<ExportEntry> materials = sourceExports.Where(export => export.IsA("BioPlanet"))
            .SelectMany(planet => new[]
            {
                planet.GetProperty<ObjectProperty>("PlanetMaterial")?.ResolveToEntry(sourceGalaxy.FileRef) as ExportEntry,
                planet.GetProperty<ObjectProperty>("CloudMaterial")?.ResolveToEntry(sourceGalaxy.FileRef) as ExportEntry
            })
            .Where(material => material is not null && !material.IsTrash()).ToList();
        sourceExports.AddRange(materials);
        sourceExports = sourceExports.DistinctBy(export => export.UIndex).ToList();
        HashSet<string> sourceKeys = sourceExports.Select(GalaxySyncKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<ExportEntry> companionOnly = GetGalaxyExports(companionGalaxy)
            .Where(export => !sourceKeys.Contains(GalaxySyncKey(export))).ToList();
        HashSet<int> companionOnlyIndexes = companionOnly.Select(export => export.UIndex).ToHashSet();
        foreach (ExportEntry extraRoot in companionOnly.Where(export =>
                     export.Parent is not ExportEntry parent || !companionOnlyIndexes.Contains(parent.UIndex)))
        {
            EntryPruner.TrashEntryAndDescendants(extraRoot);
        }
        return sourceExports;
    }

    private void BuildHierarchy(ExportEntry galaxy)
    {
        _nodesByUIndex.Clear();
        _tlkCache.Clear();
        HashSet<int> visited = [];
        _rootNode = BuildNode(galaxy, null, visited);
        if (_rootNode is null)
        {
            throw new InvalidDataException("The SFXGalaxy hierarchy could not be read.");
        }
    }

    private SFXGalaxyNode BuildNode(ExportEntry export, SFXGalaxyNode parent, HashSet<int> visited)
    {
        if (!visited.Add(export.UIndex))
        {
            return null;
        }

        PropertyCollection properties = export.GetProperties();
        SFXGalaxyNodeKind kind = Classify(export, properties);
        bool showOrbit = export.IsA("BioPlanet")
            && properties.GetProp<EnumProperty>("OrbitRing")?.Value.Name != "OR_NONE";
        int clusterTextureUIndex = kind == SFXGalaxyNodeKind.Cluster
            ? properties.GetProp<ObjectProperty>("ClusterTexture")?.Value ?? 0
            : 0;
        SFXGalaxyNode node = new()
        {
            Export = export,
            Parent = parent,
            Kind = kind,
            DisplayName = ResolveDisplayName(export, properties, kind),
            Description = ResolveDescription(properties),
            ShowOrbit = showOrbit,
            ClusterTextureUIndex = clusterTextureUIndex,
            PosX = properties.GetProp<IntProperty>("PosX")?.Value ?? MapExtent / 2,
            PosY = properties.GetProp<IntProperty>("PosY")?.Value ?? MapExtent / 2
        };
        if (kind == SFXGalaxyNodeKind.Cluster
            && properties.GetProp<ArrayProperty<ObjectProperty>>("RelayConnections") is { } relayLinks)
        {
            foreach (ObjectProperty link in relayLinks)
            {
                if (link.Value > 0 && !node.RelayConnectionUIndexes.Contains(link.Value))
                {
                    node.RelayConnectionUIndexes.Add(link.Value);
                }
            }
        }
        _nodesByUIndex[export.UIndex] = node;

        if (kind == SFXGalaxyNodeKind.System)
        {
            node.Children.Add(new SFXGalaxyNode
            {
                Export = export,
                Parent = node,
                Kind = SFXGalaxyNodeKind.Star,
                DisplayName = $"{node.DisplayName} star",
                Description = "The system's implicit central star. Its appearance is stored on SFXSystem as SunColor, StarColor, and FlareTint.",
                IsImplicitStar = true,
                PosX = MapExtent / 2,
                PosY = MapExtent / 2
            });
        }

        // LE3 serializes the hierarchy through Children and keeps its typed arrays as table-ID
        // lookups. LE2 has no Children property and serializes its hierarchy through the typed
        // Clusters, Systems, Planets, and Features arrays declared in LE2's SFXGame.
        foreach (string childArrayName in GetSerializedChildArrayNames(export))
        {
            foreach (ObjectProperty childReference in properties
                         .GetProp<ArrayProperty<ObjectProperty>>(childArrayName)?.ToList() ?? [])
            {
                if (childReference.ResolveToEntry(Pcc) is not ExportEntry childExport || childExport.IsTrash())
                {
                    continue;
                }

                SFXGalaxyNode child = BuildNode(childExport, node, visited);
                if (child is not null)
                {
                    node.Children.Add(child);
                }
            }
        }

        return node;
    }

    private static IEnumerable<string> GetSerializedChildArrayNames(ExportEntry export)
    {
        if (export.Game == MEGame.LE3)
        {
            return ["Children"];
        }
        if (export.Game != MEGame.LE2)
        {
            return [];
        }
        if (export.IsA("SFXGalaxy")) return ["Clusters"];
        if (export.IsA("SFXCluster")) return ["Systems"];
        if (export.IsA("SFXSystem")) return ["Planets"];
        if (export.IsA("BioPlanet")) return ["Features"];
        return [];
    }

    private static SFXGalaxyNodeKind Classify(ExportEntry export, PropertyCollection properties)
    {
        if (export.IsA("SFXGalaxy")) return SFXGalaxyNodeKind.Galaxy;
        if (export.IsA("SFXCluster")) return SFXGalaxyNodeKind.Cluster;
        if (export.IsA("SFXSystem")) return SFXGalaxyNodeKind.System;
        if (export.IsA("SFXGalaxyMapMassRelay")
            || export.ClassName.Contains("MassRelay", StringComparison.OrdinalIgnoreCase)) return SFXGalaxyNodeKind.MassRelay;
        if (export.IsA("SFXGalaxyMapFuelDepot")
            || export.ClassName.Contains("FuelDepot", StringComparison.OrdinalIgnoreCase)) return SFXGalaxyNodeKind.FuelDepot;
        if (export.IsA("SFXGalaxyMapReaper")
            || export.ClassName.Contains("Reaper", StringComparison.OrdinalIgnoreCase)) return SFXGalaxyNodeKind.Reaper;
        if (export.IsA("SFXPlanetFeatureGAWAsset")) return SFXGalaxyNodeKind.WarAsset;
        if (export.IsA("SFXPlanetFeature")) return SFXGalaxyNodeKind.Feature;
        if (export.IsA("BioPlanet"))
        {
            string systemType = properties.GetProp<EnumProperty>("SystemLevelType")?.Value.Name ?? string.Empty;
            string orbitType = properties.GetProp<EnumProperty>("OrbitRing")?.Value.Name ?? string.Empty;
            if (orbitType.Contains("ASTEROID", StringComparison.OrdinalIgnoreCase)) return SFXGalaxyNodeKind.AsteroidBelt;
            if (systemType.Contains("ANOMALY", StringComparison.OrdinalIgnoreCase)) return SFXGalaxyNodeKind.Anomaly;
            return SFXGalaxyNodeKind.Planet;
        }
        return SFXGalaxyNodeKind.Object;
    }

    private string ResolveDisplayName(ExportEntry export, PropertyCollection properties, SFXGalaxyNodeKind kind)
    {
        if (properties.GetProp<StringRefProperty>("DisplayName") is { Value: > 0 } displayName)
        {
            string resolved = ResolveTlk(displayName.Value);
            if (!string.IsNullOrWhiteSpace(resolved))
            {
                return resolved;
            }
        }

        string assetName = properties.GetProp<StrProperty>("AssetName")?.Value?.Trim();
        if (!string.IsNullOrWhiteSpace(assetName))
        {
            return assetName;
        }

        if (kind == SFXGalaxyNodeKind.Galaxy)
        {
            return "The Milky Way";
        }
        string objectName = export.ObjectNameString.Replace('_', ' ').Trim();
        return !string.IsNullOrWhiteSpace(objectName) ? objectName : $"{KindName(kind)} {export.ObjectName.Number}";
    }

    private string ResolveDescription(PropertyCollection properties)
    {
        foreach (string propertyName in new[] { "Description", "PlanetPlotLabel", "LandingSiteText", "ButtonLabel" })
        {
            if (properties.GetProp<StringRefProperty>(propertyName) is { Value: > 0 } stringRef)
            {
                string resolved = ResolveTlk(stringRef.Value);
                if (!string.IsNullOrWhiteSpace(resolved))
                {
                    return resolved.Replace("\r", " ").Replace("\n", " ");
                }
            }
        }
        return string.Empty;
    }

    private string ResolveTlk(int stringRef)
    {
        if (_tlkCache.TryGetValue(stringRef, out string cached))
        {
            return cached;
        }

        string value;
        try
        {
            value = TLKManagerWPF.GlobalFindStrRefbyID(stringRef, Pcc)?.Trim().Trim('"') ?? string.Empty;
            if (value.Equals("No Data", StringComparison.OrdinalIgnoreCase) || value.StartsWith("No TLK", StringComparison.OrdinalIgnoreCase))
            {
                value = string.Empty;
            }
        }
        catch
        {
            value = string.Empty;
        }
        _tlkCache[stringRef] = value;
        return value;
    }

    private void RebuildHierarchy(int currentUIndex = 0, int selectedUIndex = 0, bool selectedWasStar = false, int editableExportUIndex = 0)
    {
        if (Pcc is null)
        {
            return;
        }

        ExportEntry galaxy = GetGalaxyRoot(Pcc);
        if (galaxy is null)
        {
            return;
        }

        _clusterBackgroundCache.Clear();
        BuildHierarchy(galaxy);
        HierarchyRoots.ClearEx();
        HierarchyRoots.Add(_rootNode);

        SFXGalaxyNode current = _nodesByUIndex.GetValueOrDefault(currentUIndex) ?? _rootNode;
        SFXGalaxyNode selected = _nodesByUIndex.GetValueOrDefault(selectedUIndex) ?? current;
        if (selectedWasStar && selected.Kind == SFXGalaxyNodeKind.System)
        {
            selected = selected.Children.FirstOrDefault(c => c.IsImplicitStar) ?? selected;
        }

        _suppressCanvasRender = true;
        _suppressPropertyExportRefresh = true;
        try
        {
            CurrentNode = current;
            SelectedNode = selected;
            RefreshPropertyExports(editableExportUIndex);
        }
        finally
        {
            _suppressPropertyExportRefresh = false;
            _suppressCanvasRender = false;
        }

        RenderCurrentLevel();
        RefreshActiveSearchResults();
        SelectTreeNode(selected);
    }

    private void NavigateTo(SFXGalaxyNode node)
    {
        if (!CanEnter(node))
        {
            return;
        }
        _suppressCanvasRender = true;
        try
        {
            CurrentNode = node;
            SelectedNode = node;
        }
        finally
        {
            _suppressCanvasRender = false;
        }
        ResetViewportTransform();
        RenderCurrentLevel();
        SelectTreeNode(node);
    }

    private static bool CanEnter(SFXGalaxyNode node) => node is not null && !node.IsImplicitStar
        && node.Kind is SFXGalaxyNodeKind.Galaxy or SFXGalaxyNodeKind.Cluster or SFXGalaxyNodeKind.System;

    private void NavigateIntoSelected() => NavigateTo(SelectedNode);

    private void NavigateBack()
    {
        if (CurrentNode?.Parent is SFXGalaxyNode parent)
        {
            _suppressCanvasRender = true;
            try
            {
                CurrentNode = parent;
                SelectedNode = parent;
            }
            finally
            {
                _suppressCanvasRender = false;
            }
            ResetViewportTransform();
            RenderCurrentLevel();
            SelectTreeNode(parent);
        }
    }

    private void BuildBreadcrumbs()
    {
        if (BreadcrumbPanel is null)
        {
            return;
        }
        BreadcrumbPanel.Children.Clear();
        if (CurrentNode is null)
        {
            return;
        }

        List<SFXGalaxyNode> path = [];
        for (SFXGalaxyNode node = CurrentNode; node is not null; node = node.Parent)
        {
            path.Add(node);
        }
        path.Reverse();

        foreach (SFXGalaxyNode node in path)
        {
            if (BreadcrumbPanel.Children.Count > 0)
            {
                BreadcrumbPanel.Children.Add(new TextBlock
                {
                    Text = "›", Margin = new Thickness(6, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center,
                    Foreground = Brushes.Gray
                });
            }
            Button button = new()
            {
                Content = node.DisplayName,
                Padding = new Thickness(4, 1, 4, 1),
                Tag = node,
                FontWeight = node == CurrentNode ? FontWeights.SemiBold : FontWeights.Normal
            };
            button.Click += (_, _) => NavigateTo((SFXGalaxyNode)button.Tag);
            BreadcrumbPanel.Children.Add(button);
        }
    }

    private void RenderCurrentLevel()
    {
        if (MapCanvas is null)
        {
            return;
        }

        MapCanvas.Children.Clear();
        _markerElements.Clear();
        _visibleCenters.Clear();
        if (CurrentNode is null)
        {
            return;
        }

        DrawLevelBackground();
        if (ShowCoordinateGrid)
        {
            DrawCoordinateGrid();
        }
        if (CurrentNode.Kind == SFXGalaxyNodeKind.Galaxy)
        {
            DrawRelayConnections();
        }
        if (CurrentNode.Kind == SFXGalaxyNodeKind.System)
        {
            DrawSystemOrbits();
        }

        foreach (SFXGalaxyNode node in CurrentNode.Children)
        {
            DrawMarker(node);
        }
        OnPropertyChanged(nameof(CurrentObjectCountText));
    }

    private void MapViewport_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.Handled || e.LeftButton != MouseButtonState.Pressed || _dragNode is not null || _relaySource is not null)
        {
            return;
        }

        _isViewportPanning = true;
        _viewportPanStart = e.GetPosition(MapViewport);
        _viewportPanOrigin = new Point(_viewportPanX, _viewportPanY);
        MapViewport.Cursor = Cursors.SizeAll;
        Mouse.Capture(MapViewport);
        e.Handled = true;
    }

    private void MapViewport_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isViewportPanning)
        {
            return;
        }
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            EndViewportPan();
            return;
        }

        Vector delta = e.GetPosition(MapViewport) - _viewportPanStart;
        _viewportPanX = _viewportPanOrigin.X + delta.X;
        _viewportPanY = _viewportPanOrigin.Y + delta.Y;
        CoerceViewportPan();
        ApplyViewportTransform();
        e.Handled = true;
    }

    private void MapViewport_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isViewportPanning)
        {
            return;
        }
        EndViewportPan();
        e.Handled = true;
    }

    private void MapViewport_LostMouseCapture(object sender, MouseEventArgs e)
    {
        _isViewportPanning = false;
        if (MapViewport is not null)
        {
            MapViewport.Cursor = Cursors.Arrow;
        }
    }

    private void MapViewport_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (MapViewport is null || MapViewport.ActualWidth <= 0 || MapViewport.ActualHeight <= 0)
        {
            return;
        }

        Point focus = e.GetPosition(MapViewport);
        double oldZoom = _viewportZoom;
        double zoomSteps = e.Delta / 120.0;
        _viewportZoom = Math.Clamp(oldZoom * Math.Pow(1.15, zoomSteps), 0.5, 8.0);
        if (Math.Abs(_viewportZoom - oldZoom) < 0.0001)
        {
            e.Handled = true;
            return;
        }

        double zoomRatio = _viewportZoom / oldZoom;
        _viewportPanX = focus.X - (focus.X - _viewportPanX) * zoomRatio;
        _viewportPanY = focus.Y - (focus.Y - _viewportPanY) * zoomRatio;
        CoerceViewportPan();
        ApplyViewportTransform();
        e.Handled = true;
    }

    private void MapViewport_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        CoerceViewportPan();
        ApplyViewportTransform();
    }

    private void EndViewportPan()
    {
        _isViewportPanning = false;
        if (MapViewport is not null)
        {
            MapViewport.Cursor = Cursors.Arrow;
        }
        if (Mouse.Captured == MapViewport)
        {
            Mouse.Capture(null);
        }
    }

    private void ResetViewportTransform()
    {
        _viewportZoom = 1;
        _viewportPanX = 0;
        _viewportPanY = 0;
        ApplyViewportTransform();
    }

    private void CoerceViewportPan()
    {
        if (MapViewport is null || MapViewport.ActualWidth <= 0 || MapViewport.ActualHeight <= 0)
        {
            return;
        }

        _viewportPanX = CoerceViewportAxis(_viewportPanX, MapViewport.ActualWidth, _viewportZoom);
        _viewportPanY = CoerceViewportAxis(_viewportPanY, MapViewport.ActualHeight, _viewportZoom);
    }

    private static double CoerceViewportAxis(double offset, double viewportSize, double zoom)
    {
        double transformedSize = viewportSize * zoom;
        if (transformedSize <= viewportSize)
        {
            double centeredOffset = (viewportSize - transformedSize) / 2;
            double panAllowance = viewportSize * 0.25;
            return Math.Clamp(offset, centeredOffset - panAllowance, centeredOffset + panAllowance);
        }

        double edgeAllowance = viewportSize * 0.1;
        return Math.Clamp(offset, viewportSize - transformedSize - edgeAllowance, edgeAllowance);
    }

    private void ApplyViewportTransform()
    {
        if (MapViewportTransform is not null)
        {
            MapViewportTransform.Matrix = new Matrix(
                _viewportZoom, 0,
                0, _viewportZoom,
                _viewportPanX, _viewportPanY);
        }
    }

    private void DrawLevelBackground()
    {
        ImageSource background = CurrentNode.Kind switch
        {
            SFXGalaxyNodeKind.Galaxy => _galaxyBackground,
            SFXGalaxyNodeKind.Cluster => GetClusterBackground(CurrentNode),
            _ => null
        };
        if (background is null)
        {
            DrawSpaceBackground();
            return;
        }

        MapCanvas.Children.Add(new Image
        {
            Width = MapExtent,
            Height = MapExtent,
            Source = background,
            Stretch = Stretch.Fill,
            IsHitTestVisible = false,
            SnapsToDevicePixels = true
        });
    }

    private void UpdateMarkerSelectionVisuals(SFXGalaxyNode previous, SFXGalaxyNode current)
    {
        if (previous is not null && _markerElements.TryGetValue(previous, out MarkerVisual previousVisual))
        {
            previousVisual.Body.Stroke = MarkerDefaultStrokeBrush;
            previousVisual.Body.StrokeThickness = 1.5;
        }
        if (current is not null && _markerElements.TryGetValue(current, out MarkerVisual currentVisual))
        {
            currentVisual.Body.Stroke = Brushes.White;
            currentVisual.Body.StrokeThickness = 3;
        }
    }

    private ImageSource GetClusterBackground(SFXGalaxyNode cluster)
    {
        if (cluster.ClusterTextureUIndex == 0)
        {
            return null;
        }

        (int ClusterUIndex, int TextureUIndex) cacheKey = (cluster.Export.UIndex, cluster.ClusterTextureUIndex);
        if (_clusterBackgroundCache.TryGetValue(cacheKey, out ImageSource cached))
        {
            return cached;
        }

        try
        {
            IEntry textureEntry = cluster.Export.FileRef.GetEntry(cluster.ClusterTextureUIndex);
            ExportEntry textureExport = textureEntry as ExportEntry;
            if (textureExport is null && textureEntry is ImportEntry textureImport)
            {
                EntryImporter.TryResolveImport(textureImport, out textureExport, cache: _texturePackageCache);
            }
            // Cluster textures use alpha for auxiliary game data (for example, Cluster01's
            // alpha contains a hard square), not for compositing the background artwork.
            ImageSource decoded = DecodeBackgroundTexture(textureExport, ignoreTextureAlpha: true);
            _clusterBackgroundCache[cacheKey] = decoded;
            return decoded;
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"Could not resolve ClusterTexture for {cluster.Export.InstancedFullPath}: {exception}");
            _clusterBackgroundCache[cacheKey] = null;
            return null;
        }
    }

    private void DrawSpaceBackground()
    {
        MapCanvas.Children.Add(new Image
        {
            Width = MapExtent,
            Height = MapExtent,
            Source = SpaceBackgroundImage,
            Stretch = Stretch.None,
            IsHitTestVisible = false
        });
    }

    private void DrawCoordinateGrid()
    {
        MapCanvas.Children.Add(new Image
        {
            Width = MapExtent,
            Height = MapExtent,
            Source = CoordinateGridImage,
            Stretch = Stretch.None,
            IsHitTestVisible = false
        });
        for (int coordinate = 0; coordinate < MapExtent; coordinate += 256)
        {
            TextBlock label = new() { Text = (coordinate / (double)MapExtent).ToString("0.00"), Foreground = Brushes.LightBlue, FontSize = 12, IsHitTestVisible = false };
            Canvas.SetLeft(label, coordinate + 3);
            Canvas.SetTop(label, 2);
            MapCanvas.Children.Add(label);
        }
    }

    private void DrawRelayConnections()
    {
        HashSet<(int, int)> drawn = [];
        foreach (SFXGalaxyNode cluster in CurrentNode.Children.Where(n => n.Kind == SFXGalaxyNodeKind.Cluster))
        {
            foreach (int targetUIndex in cluster.RelayConnectionUIndexes)
            {
                if (!_nodesByUIndex.TryGetValue(targetUIndex, out SFXGalaxyNode other) || other.Parent != CurrentNode)
                {
                    continue;
                }
                (int, int) key = cluster.Export.UIndex < other.Export.UIndex
                    ? (cluster.Export.UIndex, other.Export.UIndex)
                    : (other.Export.UIndex, cluster.Export.UIndex);
                if (!drawn.Add(key))
                {
                    continue;
                }
                MapCanvas.Children.Add(new Line
                {
                    X1 = Math.Clamp(cluster.PosX, 0, MapExtent),
                    Y1 = Math.Clamp(cluster.PosY, 0, MapExtent),
                    X2 = Math.Clamp(other.PosX, 0, MapExtent),
                    Y2 = Math.Clamp(other.PosY, 0, MapExtent),
                    Stroke = RelayLineBrush,
                    StrokeThickness = 2.4,
                    IsHitTestVisible = false
                });
            }
        }
    }

    private void DrawSystemOrbits()
    {
        foreach (SFXGalaxyNode node in CurrentNode.Children.Where(n => !n.IsImplicitStar && n.ShowOrbit))
        {
            double dx = Math.Clamp(node.PosX, 0, MapExtent) - MapExtent / 2.0;
            double dy = Math.Clamp(node.PosY, 0, MapExtent) - MapExtent / 2.0;
            double radius = Math.Sqrt(dx * dx + dy * dy);
            if (radius < 16)
            {
                continue;
            }
            bool isAsteroidBelt = node.Kind == SFXGalaxyNodeKind.AsteroidBelt;
            Ellipse orbit = new()
            {
                Width = radius * 2,
                Height = radius * 2,
                Stroke = isAsteroidBelt ? AsteroidOrbitBrush : PlanetOrbitBrush,
                StrokeThickness = isAsteroidBelt ? 4 : 1.2,
                StrokeDashArray = isAsteroidBelt ? AsteroidDashArray : null,
                IsHitTestVisible = false
            };
            Canvas.SetLeft(orbit, MapExtent / 2.0 - radius);
            Canvas.SetTop(orbit, MapExtent / 2.0 - radius);
            MapCanvas.Children.Add(orbit);
        }
    }

    private void DrawMarker(SFXGalaxyNode node)
    {
        double size = MarkerSize(node);
        double x = Math.Clamp(node.PosX, 0, MapExtent);
        double y = Math.Clamp(node.PosY, 0, MapExtent);
        Canvas marker = new() { Width = 230, Height = 58, Tag = node, Cursor = Cursors.Hand };
        Ellipse body = new()
        {
            Width = size,
            Height = size,
            Fill = node.KindBrush,
            Stroke = node == SelectedNode ? Brushes.White : MarkerDefaultStrokeBrush,
            StrokeThickness = node == SelectedNode ? 3 : 1.5
        };
        marker.Children.Add(body);

        if (node.Kind == SFXGalaxyNodeKind.Star)
        {
            Ellipse corona = new() { Width = size + 24, Height = size + 24, Stroke = StarCoronaBrush, StrokeThickness = 8, IsHitTestVisible = false };
            Canvas.SetLeft(corona, -12);
            Canvas.SetTop(corona, -12);
            marker.Children.Insert(0, corona);
        }

        TextBlock label = new()
        {
            Text = node.DisplayName,
            Foreground = Brushes.White,
            FontSize = node.Kind is SFXGalaxyNodeKind.Cluster or SFXGalaxyNodeKind.System ? 15 : 13,
            FontWeight = FontWeights.SemiBold,
            Background = MarkerLabelBackgroundBrush,
            Padding = new Thickness(3, 1, 3, 1),
            MaxWidth = 180,
            TextTrimming = TextTrimming.CharacterEllipsis,
            IsHitTestVisible = false
        };
        Canvas.SetLeft(label, size + 6);
        Canvas.SetTop(label, Math.Max(0, size / 2 - 10));
        marker.Children.Add(label);

        if (node.Kind == SFXGalaxyNodeKind.Cluster && CurrentNode.Kind == SFXGalaxyNodeKind.Galaxy)
        {
            Ellipse connector = new()
            {
                Width = 10,
                Height = 10,
                Fill = Brushes.IndianRed,
                Stroke = Brushes.White,
                StrokeThickness = 1,
                Cursor = Cursors.Cross,
                ToolTip = "Drag to another cluster to create a relay connection",
                Tag = node
            };
            Canvas.SetLeft(connector, size - 3);
            Canvas.SetTop(connector, size / 2 - 5);
            connector.MouseLeftButtonDown += RelayHandle_MouseLeftButtonDown;
            marker.Children.Add(connector);
        }

        marker.MouseLeftButtonDown += Marker_MouseLeftButtonDown;
        marker.MouseRightButtonUp += Marker_MouseRightButtonUp;
        Canvas.SetLeft(marker, x - size / 2);
        Canvas.SetTop(marker, y - size / 2);
        MapCanvas.Children.Add(marker);
        _markerElements[node] = new MarkerVisual(marker, body);
        _visibleCenters[node] = new Point(x, y);
    }

    private void Marker_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement { Cursor: { } cursor } && cursor == Cursors.Cross)
        {
            return;
        }
        if (sender is not FrameworkElement { Tag: SFXGalaxyNode node })
        {
            return;
        }
        SelectedNode = node;
        if (e.ClickCount == 2 && node.Kind is SFXGalaxyNodeKind.Cluster or SFXGalaxyNodeKind.System)
        {
            CancelMarkerDrag();
            NavigateTo(node);
            e.Handled = true;
            return;
        }
        if (node.IsImplicitStar)
        {
            e.Handled = true;
            return;
        }
        _dragNode = node;
        _dragStart = e.GetPosition(MapCanvas);
        _dragOrigin = new Point(node.PosX, node.PosY);
        _dragMoved = false;
        Mouse.Capture(MapCanvas);
        e.Handled = true;
    }

    private void RelayHandle_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: SFXGalaxyNode cluster })
        {
            return;
        }
        SelectedNode = cluster;
        _relaySource = cluster;
        Point pointer = e.GetPosition(MapCanvas);
        _relayPreview = new Line
        {
            X1 = Math.Clamp(cluster.PosX, 0, MapExtent),
            Y1 = Math.Clamp(cluster.PosY, 0, MapExtent),
            X2 = Math.Clamp(pointer.X, 0, MapExtent),
            Y2 = Math.Clamp(pointer.Y, 0, MapExtent),
            Stroke = Brushes.OrangeRed,
            StrokeThickness = 2,
            StrokeDashArray = RelayPreviewDashArray,
            IsHitTestVisible = false
        };
        MapCanvas.Children.Add(_relayPreview);
        Mouse.Capture(MapCanvas);
        e.Handled = true;
    }

    private void MapCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        Point pointer = e.GetPosition(MapCanvas);
        if (_relaySource is not null && _relayPreview is not null)
        {
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                CancelRelayDrag();
                return;
            }
            _relayPreview.X2 = Math.Clamp(pointer.X, 0, MapExtent);
            _relayPreview.Y2 = Math.Clamp(pointer.Y, 0, MapExtent);
            return;
        }
        if (_dragNode is null)
        {
            return;
        }
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            CancelMarkerDrag();
            return;
        }
        if (!_markerElements.TryGetValue(_dragNode, out MarkerVisual marker))
        {
            CancelMarkerDrag();
            return;
        }
        Vector delta = pointer - _dragStart;
        if (!_dragMoved && delta.Length < MarkerDragThreshold)
        {
            return;
        }
        _dragMoved = true;
        _dragNode.PosX = (int)Math.Round(Math.Clamp(_dragOrigin.X + delta.X, 0, MapExtent));
        _dragNode.PosY = (int)Math.Round(Math.Clamp(_dragOrigin.Y + delta.Y, 0, MapExtent));
        double markerSize = MarkerSize(_dragNode);
        Canvas.SetLeft(marker.Root, _dragNode.PosX - markerSize / 2);
        Canvas.SetTop(marker.Root, _dragNode.PosY - markerSize / 2);
        _visibleCenters[_dragNode] = new Point(_dragNode.PosX, _dragNode.PosY);
        UpdateStatus();
    }

    private void MapCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_relaySource is not null)
        {
            Point pointer = e.GetPosition(MapCanvas);
            SFXGalaxyNode target = _visibleCenters
                .Where(pair => pair.Key.Kind == SFXGalaxyNodeKind.Cluster && pair.Key != _relaySource)
                .OrderBy(pair => (pair.Value - pointer).Length)
                .FirstOrDefault(pair => (pair.Value - pointer).Length <= 45).Key;
            SFXGalaxyNode source = _relaySource;
            CancelRelayDrag();
            if (target is not null)
            {
                AddRelayConnection(source, target);
            }
            e.Handled = true;
            return;
        }
        if (_dragNode is not null)
        {
            SFXGalaxyNode node = _dragNode;
            bool moved = _dragMoved;
            int originX = (int)Math.Round(_dragOrigin.X);
            int originY = (int)Math.Round(_dragOrigin.Y);
            _dragNode = null;
            _dragMoved = false;
            if (Mouse.Captured == MapCanvas)
            {
                Mouse.Capture(null);
            }
            if (!moved || (node.PosX == originX && node.PosY == originY))
            {
                e.Handled = true;
                return;
            }
            PropertyCollection properties = node.Export.GetProperties();
            properties.AddOrReplaceProp(new IntProperty(node.PosX, "PosX"));
            properties.AddOrReplaceProp(new IntProperty(node.PosY, "PosY"));
            _suppressPackageRefresh = true;
            try
            {
                node.Export.WriteProperties(properties);
            }
            finally
            {
                _suppressPackageRefresh = false;
            }
            ReloadEditableExportIfShowing(node.Export);
            SynchronizeCompanionFromAuthoritative(fullHierarchy: false, [node.Export], showErrors: false);
            RenderCurrentLevel();
            UpdateStatus();
            e.Handled = true;
        }
    }

    private void MapCanvas_MouseLeave(object sender, MouseEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Released && _relaySource is not null)
        {
            CancelRelayDrag();
        }
    }

    private void MapCanvas_LostMouseCapture(object sender, MouseEventArgs e)
    {
        CancelRelayDrag();
        CancelMarkerDrag();
    }

    private void CancelMarkerDrag()
    {
        if (_dragNode is null)
        {
            return;
        }

        SFXGalaxyNode node = _dragNode;
        bool wasMoved = _dragMoved;
        int originX = (int)Math.Round(_dragOrigin.X);
        int originY = (int)Math.Round(_dragOrigin.Y);
        _dragNode = null;
        _dragMoved = false;

        if (wasMoved)
        {
            node.PosX = originX;
            node.PosY = originY;
            if (_markerElements.TryGetValue(node, out MarkerVisual marker))
            {
                double x = Math.Clamp(node.PosX, 0, MapExtent);
                double y = Math.Clamp(node.PosY, 0, MapExtent);
                double markerSize = MarkerSize(node);
                Canvas.SetLeft(marker.Root, x - markerSize / 2);
                Canvas.SetTop(marker.Root, y - markerSize / 2);
                _visibleCenters[node] = new Point(x, y);
            }
            UpdateStatus();
        }

        if (Mouse.Captured == MapCanvas)
        {
            Mouse.Capture(null);
        }
    }

    private void CancelRelayDrag()
    {
        if (_relayPreview is not null)
        {
            MapCanvas?.Children.Remove(_relayPreview);
        }
        _relayPreview = null;
        _relaySource = null;
        if (Mouse.Captured == MapCanvas)
        {
            Mouse.Capture(null);
        }
    }

    private void ReloadEditableExportIfShowing(params ExportEntry[] exports)
    {
        if (EditableExportCombo?.SelectedItem is not SFXGalaxyEditableExport current)
        {
            return;
        }
        if (exports.Any(export => export is not null && export == current.Export))
        {
            PropertiesInterpreter.LoadExport(current.Export);
            MetadataLoader.LoadExport(current.Export);
        }
    }

    private void Marker_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: SFXGalaxyNode node } marker)
        {
            return;
        }
        SelectedNode = node;
        ContextMenu menu = BuildObjectContextMenu(node);
        marker.ContextMenu = menu;
        menu.IsOpen = true;
        e.Handled = true;
    }

    private ContextMenu BuildObjectContextMenu(SFXGalaxyNode node)
    {
        ContextMenu menu = new();
        if (CanEnter(node))
        {
            MenuItem open = new() { Header = "Open" };
            open.Click += (_, _) => NavigateTo(node);
            menu.Items.Add(open);
        }

        MenuItem add = new() { Header = "Add" };
        AddCreationMenuItems(add.Items, node, null);
        if (add.Items.Count > 0)
        {
            menu.Items.Add(add);
        }

        if (node.Kind == SFXGalaxyNodeKind.Cluster)
        {
            MenuItem deleteConnection = new() { Header = "Delete connection" };
            foreach (SFXGalaxyNode connected in GetRelayConnections(node).OrderBy(n => n.DisplayName))
            {
                MenuItem item = new() { Header = connected.DisplayName };
                item.Click += (_, _) => RemoveRelayConnection(node, connected);
                deleteConnection.Items.Add(item);
            }
            deleteConnection.IsEnabled = deleteConnection.Items.Count > 0;
            menu.Items.Add(deleteConnection);
        }

        if (menu.Items.Count > 0)
        {
            menu.Items.Add(new Separator());
        }
        AddPackageEditorMenuItem(menu.Items, node);

        if (node.Parent is not null && !node.IsImplicitStar)
        {
            menu.Items.Add(new Separator());
            MenuItem clone = new() { Header = "Clone object" };
            clone.Click += (_, _) =>
            {
                SelectedNode = node;
                DuplicateSelected();
            };
            menu.Items.Add(clone);

            MenuItem delete = new() { Header = "Delete object..." };
            delete.Click += (_, _) =>
            {
                SelectedNode = node;
                DeleteSelected();
            };
            menu.Items.Add(delete);
        }
        return menu;
    }

    private void AddPackageEditorMenuItem(ItemCollection items, SFXGalaxyNode node)
    {
        if (node?.Export is not ExportEntry export)
        {
            return;
        }

        if (_packageSet?.SynchronizesSecondary == true)
        {
            MenuItem openInPackageEditor = new() { Header = "Open in Package Editor", Icon = FindResource("PackageEditorMenuIcon") };
            AddPackageEditorTarget(openInPackageEditor.Items, export, _packageSet.GalaxyMapFile);

            ExportEntry companionExport = FindCompanionExport(export);
            AddPackageEditorTarget(openInPackageEditor.Items, companionExport, _packageSet.SecondaryFile);
            items.Add(openInPackageEditor);
            return;
        }

        MenuItem open = new() { Header = "Open in Package Editor", Icon = FindResource("PackageEditorMenuIcon") };
        open.Click += (_, _) => OpenInPackageEditor(export);
        items.Add(open);
    }

    private static void AddPackageEditorTarget(ItemCollection items, ExportEntry export, string packageName)
    {
        MenuItem target = new()
        {
            Header = packageName,
            Icon = Application.Current.FindResource("PackageEditorMenuIcon"),
            IsEnabled = export is not null,
            ToolTip = export is null ? "The linked object is not present in this package." : null
        };
        if (export is not null)
        {
            target.Click += (_, _) => OpenInPackageEditor(export);
        }
        items.Add(target);
    }

    private ExportEntry FindCompanionExport(ExportEntry authoritativeExport)
    {
        if (_companionPcc is null || authoritativeExport is null)
        {
            return null;
        }

        ExportEntry match = _companionPcc.FindExport(authoritativeExport.InstancedFullPath, authoritativeExport.ClassName);
        return match is not null && !match.IsTrash() ? match : null;
    }

    private static void OpenInPackageEditor(ExportEntry export)
    {
        PackageEditorWindow packageEditor = new();
        packageEditor.Show();
        packageEditor.LoadPackage(export.FileRef, export.UIndex);
        packageEditor.Activate();
    }

    private ContextMenu BuildAddMenu(SFXGalaxyNode context, Point? position)
    {
        ContextMenu menu = new();
        AddCreationMenuItems(menu.Items, context, position);
        return menu;
    }

    private void AddCreationMenuItems(ItemCollection items, SFXGalaxyNode context, Point? position)
    {
        if (context is null)
        {
            return;
        }
        SFXGalaxyNodeKind[] kinds = context.Kind switch
        {
            SFXGalaxyNodeKind.Galaxy => [SFXGalaxyNodeKind.Cluster],
            SFXGalaxyNodeKind.Cluster => [SFXGalaxyNodeKind.System],
            SFXGalaxyNodeKind.System =>
            [
                SFXGalaxyNodeKind.Planet,
                SFXGalaxyNodeKind.AsteroidBelt,
                SFXGalaxyNodeKind.Anomaly,
                SFXGalaxyNodeKind.MassRelay,
                SFXGalaxyNodeKind.FuelDepot,
                SFXGalaxyNodeKind.Reaper
            ],
            SFXGalaxyNodeKind.Planet or SFXGalaxyNodeKind.AsteroidBelt or SFXGalaxyNodeKind.Anomaly =>
                [SFXGalaxyNodeKind.Feature, SFXGalaxyNodeKind.WarAsset],
            _ => []
        };
        foreach (SFXGalaxyNodeKind kind in kinds.Where(IsObjectKindSupported))
        {
            MenuItem item = new() { Header = KindName(kind) };
            item.Click += (_, _) => CreateCustomObject(kind, context, position);
            items.Add(item);
        }
    }

    private bool IsObjectKindSupported(SFXGalaxyNodeKind kind) => Pcc?.Game switch
    {
        MEGame.LE2 => kind is SFXGalaxyNodeKind.Cluster or SFXGalaxyNodeKind.System
            or SFXGalaxyNodeKind.Planet or SFXGalaxyNodeKind.AsteroidBelt or SFXGalaxyNodeKind.Anomaly
            or SFXGalaxyNodeKind.Feature,
        MEGame.LE3 => true,
        _ => false
    };

    private static SFXGalaxyNode ResolveAddContext(SFXGalaxyNode node)
    {
        for (SFXGalaxyNode current = node; current is not null; current = current.Parent)
        {
            if (current.Kind is SFXGalaxyNodeKind.Galaxy or SFXGalaxyNodeKind.Cluster or SFXGalaxyNodeKind.System
                or SFXGalaxyNodeKind.Planet or SFXGalaxyNodeKind.AsteroidBelt or SFXGalaxyNodeKind.Anomaly)
            {
                return current;
            }
        }
        return null;
    }

    private void MapCanvas_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.Handled || CurrentNode is null)
        {
            return;
        }
        Point position = e.GetPosition(MapCanvas);
        position.X = Math.Clamp(position.X, 0, MapExtent);
        position.Y = Math.Clamp(position.Y, 0, MapExtent);
        ContextMenu menu = BuildAddMenu(CurrentNode, position);
        if (menu.Items.Count == 0)
        {
            return;
        }
        menu.PlacementTarget = MapCanvas;
        menu.IsOpen = true;
        e.Handled = true;
    }

    private void AddRelayConnection(SFXGalaxyNode first, SFXGalaxyNode second)
    {
        if (first == second
            || (HasRelayConnection(first.Export, second.Export.UIndex)
                && HasRelayConnection(second.Export, first.Export.UIndex)))
        {
            return;
        }
        _suppressPackageRefresh = true;
        try
        {
            WriteRelayReference(first.Export, second.Export, true);
            WriteRelayReference(second.Export, first.Export, true);
            if (!first.RelayConnectionUIndexes.Contains(second.Export.UIndex))
            {
                first.RelayConnectionUIndexes.Add(second.Export.UIndex);
            }
            if (!second.RelayConnectionUIndexes.Contains(first.Export.UIndex))
            {
                second.RelayConnectionUIndexes.Add(first.Export.UIndex);
            }
        }
        finally
        {
            _suppressPackageRefresh = false;
        }
        ReloadEditableExportIfShowing(first.Export, second.Export);
        SynchronizeCompanionFromAuthoritative(fullHierarchy: false, [first.Export, second.Export], showErrors: false);
        RenderCurrentLevel();
    }

    private void RemoveRelayConnection(SFXGalaxyNode first, SFXGalaxyNode second)
    {
        _suppressPackageRefresh = true;
        try
        {
            WriteRelayReference(first.Export, second.Export, false);
            WriteRelayReference(second.Export, first.Export, false);
            first.RelayConnectionUIndexes.Remove(second.Export.UIndex);
            second.RelayConnectionUIndexes.Remove(first.Export.UIndex);
        }
        finally
        {
            _suppressPackageRefresh = false;
        }
        ReloadEditableExportIfShowing(first.Export, second.Export);
        SynchronizeCompanionFromAuthoritative(fullHierarchy: false, [first.Export, second.Export], showErrors: false);
        RenderCurrentLevel();
    }

    private static void WriteRelayReference(ExportEntry cluster, ExportEntry other, bool add)
    {
        PropertyCollection properties = cluster.GetProperties();
        ArrayProperty<ObjectProperty> connections = properties.GetProp<ArrayProperty<ObjectProperty>>("RelayConnections");
        if (connections is null)
        {
            if (!add) return;
            connections = GetOrCreateSerializedObjectArray(cluster, properties, "RelayConnections");
        }
        if (add)
        {
            if (connections.All(reference => reference.Value != other.UIndex))
            {
                connections.Add(new ObjectProperty(other));
            }
        }
        else
        {
            for (int i = connections.Count - 1; i >= 0; i--)
            {
                if (connections[i].Value == other.UIndex) connections.RemoveAt(i);
            }
        }
        cluster.WriteProperties(properties);
    }

    private static bool HasRelayConnection(ExportEntry cluster, int otherUIndex) =>
        cluster.GetProperty<ArrayProperty<ObjectProperty>>("RelayConnections")?.Any(reference => reference.Value == otherUIndex) == true;

    private IEnumerable<SFXGalaxyNode> GetRelayConnections(SFXGalaxyNode cluster) =>
        cluster.RelayConnectionUIndexes
            .Select(uIndex => _nodesByUIndex.GetValueOrDefault(uIndex))
            .Where(node => node is not null);

    private void HierarchyTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is SFXGalaxyNode node)
        {
            SelectedNode = node;
        }
    }

    private void HierarchyTree_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        DependencyObject source = e.OriginalSource as DependencyObject;
        if (FindVisualParent<ToggleButton>(source) is not null)
        {
            return;
        }
        if (FindVisualParent<TreeViewItem>(source) is { DataContext: SFXGalaxyNode node })
        {
            NavigateTo(node);
            e.Handled = true;
        }
    }

    private void HierarchyTree_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (FindVisualParent<TreeViewItem>(e.OriginalSource as DependencyObject) is not { DataContext: SFXGalaxyNode node } item)
        {
            return;
        }
        item.IsSelected = true;
        SelectedNode = node;
        ContextMenu menu = BuildObjectContextMenu(node);
        item.ContextMenu = menu;
        menu.IsOpen = true;
        e.Handled = true;
    }

    private static T FindVisualParent<T>(DependencyObject element) where T : DependencyObject
    {
        for (DependencyObject current = element; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is T match)
            {
                return match;
            }
        }
        return null;
    }

    private void TitleSearchBox_TextChanged(object sender, TextChangedEventArgs e) => RefreshTitleSearchResults();

    private void DescriptionSearchBox_TextChanged(object sender, TextChangedEventArgs e) => RefreshDescriptionSearchResults();

    private void RefreshTitleSearchResults()
    {
        string titleQuery = TitleSearchBox?.Text.Trim() ?? string.Empty;
        RefreshSearchResults(
            titleQuery,
            TitleSearchResults,
            TitleSearchResultsList,
            node => node.DisplayName?.Contains(titleQuery, StringComparison.OrdinalIgnoreCase) ?? false);
    }

    private void RefreshDescriptionSearchResults()
    {
        string descriptionQuery = DescriptionSearchBox?.Text.Trim() ?? string.Empty;
        RefreshSearchResults(
            descriptionQuery,
            DescriptionSearchResults,
            DescriptionSearchResultsList,
            node => node.Description?.Contains(descriptionQuery, StringComparison.OrdinalIgnoreCase) ?? false);
    }

    private void RefreshActiveSearchResults()
    {
        if (TitleSearchResultsList?.Visibility == Visibility.Visible)
        {
            RefreshTitleSearchResults();
        }
        else
        {
            TitleSearchResults.ClearEx();
        }

        if (DescriptionSearchResultsList?.Visibility == Visibility.Visible)
        {
            RefreshDescriptionSearchResults();
        }
        else
        {
            DescriptionSearchResults.ClearEx();
        }
    }

    private void RefreshSearchResults(
        string query,
        ObservableCollectionExtended<SFXGalaxyNode> results,
        ListBox resultsList,
        Func<SFXGalaxyNode, bool> matches)
    {
        results.ClearEx();
        if (_rootNode is null || query.Length < 2)
        {
            if (resultsList is not null)
            {
                resultsList.Visibility = Visibility.Collapsed;
            }
            return;
        }
        results.AddRange(_rootNode.SelfAndDescendants().Where(matches).Take(100));
        if (resultsList is not null)
        {
            resultsList.Visibility = results.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        bool isDescriptionSearch = ReferenceEquals(sender, DescriptionSearchBox);
        ListBox resultsList = isDescriptionSearch ? DescriptionSearchResultsList : TitleSearchResultsList;
        ObservableCollectionExtended<SFXGalaxyNode> results = isDescriptionSearch ? DescriptionSearchResults : TitleSearchResults;
        if (e.Key == Key.Escape)
        {
            resultsList.Visibility = Visibility.Collapsed;
            return;
        }
        if (e.Key == Key.Enter)
        {
            SFXGalaxyNode node = resultsList.SelectedItem as SFXGalaxyNode ?? results.FirstOrDefault();
            if (node is not null)
            {
                NavigateToSearchResult(node);
                e.Handled = true;
            }
        }
    }

    private void SearchResultsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSearchSelectionNavigation || Mouse.RightButton == MouseButtonState.Pressed)
        {
            return;
        }
        if (sender is ListBox { SelectedItem: SFXGalaxyNode node, IsKeyboardFocusWithin: true })
        {
            NavigateToSearchResult(node);
        }
    }

    private void SearchResultsList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBox { SelectedItem: SFXGalaxyNode node })
        {
            NavigateToSearchResult(node);
        }
    }

    private void SearchResultsList_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ListBox
            || FindVisualParent<ListBoxItem>(e.OriginalSource as DependencyObject) is not { DataContext: SFXGalaxyNode node } item)
        {
            return;
        }

        _suppressSearchSelectionNavigation = true;
        try
        {
            item.IsSelected = true;
        }
        finally
        {
            _suppressSearchSelectionNavigation = false;
        }
        SelectedNode = node;
        ContextMenu menu = BuildObjectContextMenu(node);
        item.ContextMenu = menu;
        menu.IsOpen = true;
        e.Handled = true;
    }

    private void NavigateToSearchResult(SFXGalaxyNode node)
    {
        SFXGalaxyNode owningView = FindOwningView(node);
        SFXGalaxyNode previousSelected = SelectedNode;
        bool viewChanged = CurrentNode != owningView;
        _suppressCanvasRender = true;
        try
        {
            CurrentNode = owningView;
            SelectedNode = node;
        }
        finally
        {
            _suppressCanvasRender = false;
        }
        TitleSearchResultsList.Visibility = Visibility.Collapsed;
        DescriptionSearchResultsList.Visibility = Visibility.Collapsed;
        if (viewChanged)
        {
            ResetViewportTransform();
            RenderCurrentLevel();
        }
        else
        {
            UpdateMarkerSelectionVisuals(previousSelected, node);
        }
        SelectTreeNode(node);
    }

    private static SFXGalaxyNode FindOwningView(SFXGalaxyNode node)
    {
        for (SFXGalaxyNode current = node; current is not null; current = current.Parent)
        {
            if (current.Kind is SFXGalaxyNodeKind.Galaxy or SFXGalaxyNodeKind.Cluster or SFXGalaxyNodeKind.System)
            {
                return current == node && current.Parent is not null ? current.Parent : current;
            }
        }
        return node;
    }

    private void RefreshPropertyExports(int preferredExportUIndex = 0)
    {
        EditableExports.ClearEx();
        PropertiesInterpreter?.UnloadExport();
        MetadataLoader?.UnloadExport();
        if (SelectedNode?.Export is not ExportEntry export)
        {
            return;
        }

        string label = SelectedNode.IsImplicitStar ? "SFXSystem (star properties)" : $"Object: {export.ObjectName.Instanced}";
        EditableExports.Add(new SFXGalaxyEditableExport(export, label));
        if (!SelectedNode.IsImplicitStar
            && export.GetProperty<ObjectProperty>("Appearance")?.ResolveToEntry(Pcc) is ExportEntry appearance
            && !appearance.IsTrash())
        {
            EditableExports.Add(new SFXGalaxyEditableExport(appearance, $"Appearance: {appearance.ObjectName.Instanced}"));
        }

        SFXGalaxyEditableExport preferred = preferredExportUIndex != 0
            ? EditableExports.FirstOrDefault(option => option.Export.UIndex == preferredExportUIndex)
            : null;
        EditableExportCombo.SelectedItem = preferred ?? EditableExports[0];
    }

    internal static bool HasPlanetMaterialReference(ExportEntry planet)
    {
        PropertyCollection properties = planet?.GetProperties();
        return properties?.GetProp<ObjectProperty>("PlanetMaterial") is { Value: not 0 }
               || properties?.GetProp<ObjectProperty>("CloudMaterial") is { Value: not 0 };
    }

    private void OpenPlanetMaterialEditor_Click(object sender, RoutedEventArgs e)
    {
        if (!CanOpenPlanetMaterialEditor)
        {
            return;
        }

        IsPlanetMaterialEditorOpen = true;
        RefreshPlanetMaterialSlots(forceReload: true);
    }

    private void ClosePlanetMaterialEditor_Click(object sender, RoutedEventArgs e) => ClosePlanetMaterialEditor();

    private void ClosePlanetMaterialEditor()
    {
        IsPlanetMaterialEditorOpen = false;
        _loadedMaterialPreviewKey = null;
        PlanetMaterialMeshViewer?.UnloadExport();
        if (PlanetMaterialMeshViewer is not null)
        {
            PlanetMaterialMeshViewer.OverlayMaterials = null;
            PlanetMaterialMeshViewer.LiveMaterialSourceOverrides = null;
        }
        PlanetMaterialSlots.ClearEx();
        SelectedPlanetMaterialSlot = null;
    }

    private void RefreshPlanetMaterialSlots(bool forceReload = false)
    {
        string selectedProperty = SelectedPlanetMaterialSlot?.PropertyName;
        List<SFXGalaxyPlanetMaterialSlot> newSlots = [];

        if (SelectedNode?.Export is { } planet && planet.IsA("BioPlanet"))
        {
            PropertyCollection properties = planet.GetProperties();
            if (properties.GetProp<ObjectProperty>("PlanetMaterial") is { Value: not 0 })
            {
                newSlots.Add(new SFXGalaxyPlanetMaterialSlot("PlanetMaterial", "Planet surface", PlanetMeshPath));
            }
            if (properties.GetProp<ObjectProperty>("CloudMaterial") is { Value: not 0 })
            {
                newSlots.Add(new SFXGalaxyPlanetMaterialSlot("CloudMaterial", "Cloud layer", CloudMeshPath));
            }
        }

        if (newSlots.Count == 0)
        {
            ClosePlanetMaterialEditor();
            return;
        }

        SFXGalaxyPlanetMaterialSlot targetSlot = newSlots.FirstOrDefault(slot =>
            slot.PropertyName.Equals(selectedProperty, StringComparison.OrdinalIgnoreCase)) ?? newSlots[0];

        bool slotsChanged = PlanetMaterialSlots.Count != newSlots.Count
            || !PlanetMaterialSlots.SequenceEqual(newSlots);
        if (slotsChanged)
        {
            _selectedPlanetMaterialSlot = null;
            PlanetMaterialSlots.ReplaceAll(newSlots);
        }

        if (forceReload)
        {
            _loadedMaterialPreviewKey = null;
        }

        SetProperty(ref _selectedPlanetMaterialSlot, targetSlot, nameof(SelectedPlanetMaterialSlot));
        if (IsPlanetMaterialEditorOpen)
        {
            LoadSelectedPlanetMaterialPreview();
        }
    }

    private ExportEntry ResolveSelectedPlanetMaterial(out ObjectProperty materialReference)
    {
        materialReference = null;
        if (SelectedNode?.Export is not { } planet || SelectedPlanetMaterialSlot is not { } slot)
        {
            return null;
        }

        materialReference = planet.GetProperty<ObjectProperty>(slot.PropertyName);
        return materialReference?.ResolveToExport(Pcc, _texturePackageCache);
    }

    private void LoadSelectedPlanetMaterialPreview()
    {
        if (!IsPlanetMaterialEditorOpen || _galaxyArtPcc is null || SelectedNode?.Export is not { } planet || SelectedPlanetMaterialSlot is not { } slot)
        {
            _loadedMaterialPreviewKey = null;
            PlanetMaterialMeshViewer?.UnloadExport();
            return;
        }

        ExportEntry material = ResolveSelectedPlanetMaterial(out _);
        ExportEntry mesh = _galaxyArtPcc.FindExport(slot.MeshPath, "StaticMesh");
        if (material is null || mesh is null)
        {
            _loadedMaterialPreviewKey = null;
            PlanetMaterialMeshViewer?.UnloadExport();
            MessageBox.Show(this,
                material is null
                    ? $"The selected planet's {slot.PropertyName} reference could not be resolved."
                    : $"{_packageSet.GalaxyArtFile} does not contain the preview mesh {slot.MeshPath}.",
                "Planet material preview", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        (int PlanetUIndex, string PropertyName, int MaterialUIndex) key = (planet.UIndex, slot.PropertyName, material.UIndex);
        if (_loadedMaterialPreviewKey == key)
        {
            return;
        }

        PlanetMaterialMeshViewer?.UnloadExport();
        PlanetMaterialMeshViewer.LiveMaterialSourceOverrides = [material];
        PlanetMaterialMeshViewer.OverlayMaterials = [material];
        PlanetMaterialMeshViewer.LoadExport(mesh);
        _loadedMaterialPreviewKey = key;
    }

    private async Task RandomizePlanetMaterialScalars(LiveMaterialEditorMaterial material)
    {
        if (SelectedNode?.Export is not { } planet || SelectedPlanetMaterialSlot is not { } slot)
        {
            return;
        }

        BioPlanetReferenceCatalog catalog = await LoadBioPlanetRandomizationCatalog();
        if (catalog is null || !ReferenceEquals(PlanetMaterialMeshViewer.SelectedLiveMaterial, material)
                            || SelectedNode?.Export != planet || SelectedPlanetMaterialSlot != slot)
        {
            return;
        }

        BioPlanetMaterialLayer layer = GetMaterialLayer(slot);
        HashSet<string> targetNames = material.ScalarParameters.Select(parameter => parameter.ParameterName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<BioPlanetReferenceProfile> profiles = catalog.Profiles
            .Where(profile => profile.Layer == layer && profile.Scalars.Keys.Any(targetNames.Contains))
            .ToList();
        if (profiles.Count == 0)
        {
            ShowMissingBioPlanetProfiles(slot, "scalar");
            return;
        }

        (BioPlanetReferenceProfile first, BioPlanetReferenceProfile second, float firstWeight, float secondWeight) =
            PickBioPlanetProfiles(profiles);
        int changed = 0;
        foreach (LiveScalarMaterialParameter parameter in material.ScalarParameters)
        {
            bool hasFirst = first.Scalars.TryGetValue(parameter.ParameterName, out float firstValue);
            bool hasSecond = second.Scalars.TryGetValue(parameter.ParameterName, out float secondValue);
            if (!hasFirst && !hasSecond)
            {
                continue;
            }

            parameter.Value = hasFirst && hasSecond
                ? firstValue * firstWeight + secondValue * secondWeight
                : hasFirst ? firstValue : secondValue;
            changed++;
        }
        StatusText = $"Randomized {changed} {slot.DisplayName.ToLowerInvariant()} scalar parameters by blending official BioPlanet profiles.";
    }

    private async Task RandomizePlanetMaterialVectors(LiveMaterialEditorMaterial material)
    {
        if (SelectedNode?.Export is not { } planet || SelectedPlanetMaterialSlot is not { } slot)
        {
            return;
        }

        BioPlanetReferenceCatalog catalog = await LoadBioPlanetRandomizationCatalog();
        if (catalog is null || !ReferenceEquals(PlanetMaterialMeshViewer.SelectedLiveMaterial, material)
                            || SelectedNode?.Export != planet || SelectedPlanetMaterialSlot != slot)
        {
            return;
        }

        BioPlanetMaterialLayer layer = GetMaterialLayer(slot);
        HashSet<string> targetNames = material.VectorParameters.Select(parameter => parameter.ParameterName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<BioPlanetReferenceProfile> profiles = catalog.Profiles
            .Where(profile => profile.Layer == layer && profile.Vectors.Keys.Any(targetNames.Contains))
            .ToList();
        if (profiles.Count == 0)
        {
            ShowMissingBioPlanetProfiles(slot, "vector");
            return;
        }

        (BioPlanetReferenceProfile first, BioPlanetReferenceProfile second, float firstWeight, float secondWeight) =
            PickBioPlanetProfiles(profiles);
        int changed = 0;
        foreach (LiveVectorMaterialParameter parameter in material.VectorParameters)
        {
            bool hasFirst = first.Vectors.TryGetValue(parameter.ParameterName, out BioPlanetReferenceVector firstValue);
            bool hasSecond = second.Vectors.TryGetValue(parameter.ParameterName, out BioPlanetReferenceVector secondValue);
            if (!hasFirst && !hasSecond)
            {
                continue;
            }

            BioPlanetReferenceVector value = hasFirst && hasSecond
                ? new BioPlanetReferenceVector(
                    firstValue.R * firstWeight + secondValue.R * secondWeight,
                    firstValue.G * firstWeight + secondValue.G * secondWeight,
                    firstValue.B * firstWeight + secondValue.B * secondWeight,
                    firstValue.A * firstWeight + secondValue.A * secondWeight)
                : hasFirst ? firstValue : secondValue;
            parameter.SetValue(value.R, value.G, value.B, value.A);
            changed++;
        }
        StatusText = $"Randomized {changed} {slot.DisplayName.ToLowerInvariant()} vector parameters by blending official BioPlanet profiles.";
    }

    private async Task<BioPlanetReferenceCatalog> LoadBioPlanetRandomizationCatalog()
    {
        IsBusy = true;
        BusyText = "Loading official BioPlanet material profiles from the LE3 Asset Database...";
        try
        {
            BioPlanetReferenceCatalog catalog = await BioPlanetRandomizationCatalog.GetCatalogAsync(MEGame.LE3);
            if (!string.IsNullOrWhiteSpace(catalog.Error))
            {
                MessageBox.Show(this, catalog.Error, "BioPlanet material randomization",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return null;
            }
            return catalog;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static BioPlanetMaterialLayer GetMaterialLayer(SFXGalaxyPlanetMaterialSlot slot) =>
        slot.PropertyName.Equals("CloudMaterial", StringComparison.OrdinalIgnoreCase)
            ? BioPlanetMaterialLayer.Cloud
            : BioPlanetMaterialLayer.Planet;

    private static (BioPlanetReferenceProfile First, BioPlanetReferenceProfile Second,
        float FirstWeight, float SecondWeight) PickBioPlanetProfiles(IReadOnlyList<BioPlanetReferenceProfile> profiles)
    {
        BioPlanetReferenceProfile first = profiles[Random.Shared.Next(profiles.Count)];
        BioPlanetReferenceProfile second = first;
        if (profiles.Count > 1)
        {
            do
            {
                second = profiles[Random.Shared.Next(profiles.Count)];
            } while (ReferenceEquals(first, second));
        }

        float firstWeight = profiles.Count > 1 ? 0.4f + Random.Shared.NextSingle() * 0.2f : 1f;
        return (first, second, firstWeight, 1f - firstWeight);
    }

    private void ShowMissingBioPlanetProfiles(SFXGalaxyPlanetMaterialSlot slot, string parameterType)
    {
        MessageBox.Show(this,
            $"The LE3 Asset Database has no official {slot.DisplayName.ToLowerInvariant()} profiles matching this material's {parameterType} parameter names.",
            "BioPlanet material randomization", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private bool SavePlanetMaterialToCurrent(LiveMaterialEditorMaterial material)
    {
        ExportEntry currentMaterial = ResolveSelectedPlanetMaterial(out _)
            ?? throw new InvalidOperationException("The selected BioPlanet material reference can no longer be resolved.");
        if (material.SourceEntry is not ExportEntry source || currentMaterial != source)
        {
            throw new InvalidOperationException("The previewed material is no longer assigned to this planet layer.");
        }
        if (source.FileRef != Pcc || !source.IsA("MaterialInstanceConstant"))
        {
            throw new InvalidOperationException("Only a MaterialInstanceConstant stored in the authoritative galaxy map package can be overwritten.");
        }

        _suppressPackageRefresh = true;
        try
        {
            MeshRenderer.WriteLiveMaterialParameters(source, material);
            if (SynchronizeCompanionFromAuthoritative(fullHierarchy: false, [source], showErrors: true,
                    includeExplicitExternalExports: true) && _packageSet.SynchronizesSecondary)
            {
                CompanionSyncStatus = $"Updated {source.InstancedFullPath} and mirrored its serialized MIC parameters.";
            }
            UpdateStatus();
            return true;
        }
        finally
        {
            _suppressPackageRefresh = false;
        }
    }

    private bool SavePlanetMaterialAsNew(LiveMaterialEditorMaterial material)
    {
        if (SelectedNode?.Export is not { } planet || SelectedPlanetMaterialSlot is not { } slot)
        {
            throw new InvalidOperationException("Select a BioPlanet material layer before creating a MIC.");
        }
        ExportEntry source = ResolveSelectedPlanetMaterial(out ObjectProperty sourceReference)
            ?? throw new InvalidOperationException("The selected BioPlanet material reference can no longer be resolved.");
        if (material.SourceEntry is not ExportEntry previewSource || source != previewSource)
        {
            throw new InvalidOperationException("The previewed material is no longer assigned to this planet layer.");
        }

        string defaultName = GetUniquePlanetMaterialName(planet, $"{source.ObjectName.Name}_Edited");
        string newName = PromptDialog.Prompt(this,
            "Name the new MaterialInstanceConstant:",
            $"Create {slot.DisplayName} MIC",
            defaultName,
            selectText: true,
            validator: value => ValidatePlanetMaterialName(planet, value));
        if (newName is null)
        {
            return false;
        }

        ExportEntry newMaterial = null;
        bool planetRepointed = false;
        _suppressPackageRefresh = true;
        try
        {
            newMaterial = Pcc.CreateExport(new NameReference(newName.Trim()),
                "MaterialInstanceConstant", planet, indexed: false);
            newMaterial.WriteProperties(new PropertyCollection
            {
                new ObjectProperty(sourceReference.Value, "Parent"),
                CommonStructs.GuidProp(Guid.NewGuid(), "m_Guid")
            });
            MeshRenderer.WriteLiveMaterialParameters(newMaterial, material);

            PropertyCollection planetProperties = planet.GetProperties();
            planetProperties.AddOrReplaceProp(new ObjectProperty(newMaterial, slot.PropertyName));
            planet.WriteProperties(planetProperties);
            planetRepointed = true;

            bool synchronized = SynchronizeCompanionFromAuthoritative(fullHierarchy: true, changedExports: null, showErrors: true);
            RefreshPropertyExports();
            if (synchronized && _packageSet.SynchronizesSecondary)
            {
                CompanionSyncStatus = $"Created {newMaterial.InstancedFullPath}, repointed {slot.PropertyName}, and synchronized the galaxy hierarchy.";
            }
            UpdateStatus();
            int expectedGeneration = _packageLoadGeneration;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (_packageLoadGeneration == expectedGeneration && IsPlanetMaterialEditorOpen
                    && SelectedNode?.Export == planet)
                {
                    RefreshPlanetMaterialSlots(forceReload: true);
                }
            }));
            return true;
        }
        catch
        {
            if (newMaterial is not null && !planetRepointed)
            {
                EntryPruner.TrashEntryAndDescendants(newMaterial);
            }
            throw;
        }
        finally
        {
            _suppressPackageRefresh = false;
        }
    }

    private static string GetUniquePlanetMaterialName(ExportEntry planet, string baseName)
    {
        if (ValidatePlanetMaterialName(planet, baseName).Item1)
        {
            return baseName;
        }
        for (int suffix = 2; suffix < 1000; suffix++)
        {
            string candidate = $"{baseName}_{suffix}";
            if (ValidatePlanetMaterialName(planet, candidate).Item1)
            {
                return candidate;
            }
        }
        return baseName;
    }

    private static (bool, string) ValidatePlanetMaterialName(ExportEntry planet, string value)
    {
        string name = value?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            return (false, "Enter a material name.");
        }
        if (!(char.IsLetter(name[0]) || name[0] == '_')
            || name.Skip(1).Any(character => !(char.IsLetterOrDigit(character) || character == '_')))
        {
            return (false, "Use letters, numbers, and underscores; the first character cannot be a number.");
        }

        string path = $"{planet.InstancedFullPath}.{name}";
        return planet.FileRef.FindEntry(path) is null
            ? (true, null)
            : (false, "An entry with that name already exists under this planet.");
    }

    private void EditableExportCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        PropertiesInterpreter.UnloadExport();
        MetadataLoader.UnloadExport();
        if (EditableExportCombo.SelectedItem is SFXGalaxyEditableExport selected)
        {
            PropertiesInterpreter.LoadExport(selected.Export);
            MetadataLoader.LoadExport(selected.Export);
        }
    }

    private void AddCluster_Click(object sender, RoutedEventArgs e) => AddKnownKind(SFXGalaxyNodeKind.Cluster);
    private void AddSystem_Click(object sender, RoutedEventArgs e) => AddKnownKind(SFXGalaxyNodeKind.System);
    private void AddPlanet_Click(object sender, RoutedEventArgs e) => AddKnownKind(SFXGalaxyNodeKind.Planet);
    private void AddAsteroidBelt_Click(object sender, RoutedEventArgs e) => AddKnownKind(SFXGalaxyNodeKind.AsteroidBelt);
    private void AddAnomaly_Click(object sender, RoutedEventArgs e) => AddKnownKind(SFXGalaxyNodeKind.Anomaly);
    private void AddMassRelay_Click(object sender, RoutedEventArgs e) => AddKnownKind(SFXGalaxyNodeKind.MassRelay);
    private void AddFuelDepot_Click(object sender, RoutedEventArgs e) => AddKnownKind(SFXGalaxyNodeKind.FuelDepot);
    private void AddReaper_Click(object sender, RoutedEventArgs e) => AddKnownKind(SFXGalaxyNodeKind.Reaper);
    private void AddFeature_Click(object sender, RoutedEventArgs e) => AddKnownKind(SFXGalaxyNodeKind.Feature);
    private void AddWarAsset_Click(object sender, RoutedEventArgs e) => AddKnownKind(SFXGalaxyNodeKind.WarAsset);

    private void AddKnownKind(SFXGalaxyNodeKind kind)
    {
        if (_rootNode is null || !IsObjectKindSupported(kind))
        {
            return;
        }
        SFXGalaxyNode parent = FindCreationParent(kind);
        if (parent is null)
        {
            MessageBox.Show(this, CreationParentMessage(kind), "SFXGalaxy Editor", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        CreateCustomObject(kind, parent, null);
    }

    private void AddForSelection_Click(object sender, RoutedEventArgs e)
    {
        SFXGalaxyNode context = ResolveAddContext(SelectedNode ?? CurrentNode);
        ContextMenu menu = BuildAddMenu(context, null);
        if (menu.Items.Count == 0)
        {
            MessageBox.Show(this, "Select the galaxy, a cluster, a system, or a planet before adding an object.",
                "SFXGalaxy Editor", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        menu.PlacementTarget = sender as UIElement;
        menu.IsOpen = true;
    }

    private void DuplicateSelected()
    {
        if (SelectedNode is { Parent: not null, IsImplicitStar: false } selected)
        {
            CloneObject(selected, selected.Parent);
        }
    }

    private void CreateCustomObject(SFXGalaxyNodeKind kind, SFXGalaxyNode parent, Point? requestedPosition)
    {
        string kindName = KindName(kind);
        string className = ClassNameForKind(kind);
        bool usesDisplayNameTlk = GlobalUnrealObjectInfo.GetPropertyInfo(Pcc.Game, "DisplayName", className) is not null;
        var dialog = new SFXGalaxyAddObjectDialog(this, kindName, $"New {kindName}", Pcc, usesDisplayNameTlk);
        if (dialog.ShowDialog() != true)
        {
            return;
        }
        string label = dialog.ObjectName;
        int displayNameStringRef = dialog.DisplayNameStringRef;

        ExportEntry created = null;
        bool parentReferencesAdded = false;
        int currentIndex = CurrentNode?.Export.UIndex ?? parent.Export.UIndex;
        _suppressPackageRefresh = true;
        try
        {
            string objectName = MakeObjectName(label, kind);
            created = Pcc.CreateExport(objectName, className, parent.Export, indexed: true);
            PropertyCollection properties = CreateInitialProperties(created, kind, label, displayNameStringRef, parent, requestedPosition);

            if (Pcc.Game == MEGame.LE3
                && kind is SFXGalaxyNodeKind.Planet or SFXGalaxyNodeKind.AsteroidBelt or SFXGalaxyNodeKind.Anomaly)
            {
                ExportEntry appearance = Pcc.CreateExport($"{objectName}_Appearance", "SFXGalaxyMapPlanetAppearance", created, indexed: true);
                appearance.WriteProperties(new PropertyCollection());
                AddSerializedProperty(properties, created, new ObjectProperty(appearance, "Appearance"));
            }

            created.WriteProperties(properties);
            AddChildReferences(parent, created);
            parentReferencesAdded = true;
            RebuildHierarchy(currentIndex, created.UIndex);
            SynchronizeCompanionFromAuthoritative(fullHierarchy: true, changedExports: null, showErrors: false);
            if (_nodesByUIndex.TryGetValue(created.UIndex, out SFXGalaxyNode createdNode))
            {
                SelectTreeNode(createdNode);
            }
        }
        catch (Exception exception)
        {
            if (created is not null)
            {
                if (parentReferencesAdded)
                {
                    RemoveChildReferences(parent.Export, created);
                }
                EntryPruner.TrashEntryAndDescendants(created);
            }
            MessageBox.Show(this, $"Could not create this custom object:\n\n{exception.Message}", "SFXGalaxy Editor",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _suppressPackageRefresh = false;
        }
    }

    private PropertyCollection CreateInitialProperties(ExportEntry owner, SFXGalaxyNodeKind kind, string label, int displayNameStringRef,
        SFXGalaxyNode parent, Point? requestedPosition)
    {
        int ordinal = parent.Children.Count(child => !child.IsImplicitStar);
        Point position = requestedPosition ?? new Point(
            Math.Clamp(256 + ordinal * 73 % 640, 0, MapExtent),
            Math.Clamp(300 + ordinal * 109 % 560, 0, MapExtent));
        PropertyCollection properties = [];
        AddSerializedProperty(properties, owner, new IntProperty((int)Math.Round(position.X), "PosX"));
        AddSerializedProperty(properties, owner, new IntProperty((int)Math.Round(position.Y), "PosY"));
        if (GlobalUnrealObjectInfo.GetPropertyInfo(owner.Game, "DisplayName", owner.ClassName, containingExport: owner) is not null)
        {
            AddSerializedProperty(properties, owner, new StringRefProperty(displayNameStringRef, "DisplayName"));
        }

        if (kind == SFXGalaxyNodeKind.WarAsset)
        {
            AddSerializedProperty(properties, owner, new StrProperty(label, "AssetName"));
        }

        if (kind is SFXGalaxyNodeKind.Planet or SFXGalaxyNodeKind.AsteroidBelt or SFXGalaxyNodeKind.Anomaly)
        {
            AddSerializedProperty(properties, owner, new EnumProperty(
                kind == SFXGalaxyNodeKind.Planet ? "SL_PLANET" : "SL_ANOMALY",
                "ESystemLevelType", owner.Game, "SystemLevelType"));
            AddSerializedProperty(properties, owner, new EnumProperty(
                kind switch
                {
                    SFXGalaxyNodeKind.Planet => "OR_ORBIT",
                    SFXGalaxyNodeKind.AsteroidBelt => "OR_ASTEROID",
                    _ => "OR_NONE"
                }, "EOrbitRingType", owner.Game, "OrbitRing"));
        }
        return properties;
    }

    private static void AddSerializedProperty(PropertyCollection properties, ExportEntry owner, Property property)
    {
        if (GlobalUnrealObjectInfo.GetPropertyInfo(owner.Game, property.Name, owner.ClassName, containingExport: owner) is null)
        {
            throw new InvalidOperationException($"{property.Name} is not a serialized {owner.ClassName} property in {owner.Game} metadata.");
        }
        properties.AddOrReplaceProp(property);
    }

    private static string ClassNameForKind(SFXGalaxyNodeKind kind) => kind switch
    {
        SFXGalaxyNodeKind.Cluster => "SFXCluster",
        SFXGalaxyNodeKind.System => "SFXSystem",
        SFXGalaxyNodeKind.Planet or SFXGalaxyNodeKind.AsteroidBelt or SFXGalaxyNodeKind.Anomaly => "BioPlanet",
        SFXGalaxyNodeKind.MassRelay => "SFXGalaxyMapMassRelay",
        SFXGalaxyNodeKind.FuelDepot => "SFXGalaxyMapDestroyedFuelDepot",
        SFXGalaxyNodeKind.Reaper => "SFXGalaxyMapReaper",
        SFXGalaxyNodeKind.Feature => "SFXPlanetFeature",
        SFXGalaxyNodeKind.WarAsset => "SFXPlanetFeatureGAWAsset",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "This galaxy map object type cannot be created.")
    };

    internal static string MakeObjectName(string label, SFXGalaxyNodeKind kind)
    {
        char[] characters = (label ?? string.Empty)
            .Select(character => char.IsLetterOrDigit(character) ? character : '_')
            .ToArray();
        string sanitized = new string(characters).Trim('_');
        return string.IsNullOrWhiteSpace(sanitized) || sanitized.Equals("None", StringComparison.OrdinalIgnoreCase)
            ? $"Custom{kind}"
            : sanitized;
    }

    private void CloneObject(SFXGalaxyNode template, SFXGalaxyNode parent)
    {
        bool usesDisplayNameTlk = GlobalUnrealObjectInfo.GetPropertyInfo(Pcc.Game, "DisplayName",
            template.Export.ClassName, containingExport: template.Export) is not null;
        var dialog = new SFXGalaxyAddObjectDialog(
            this,
            KindName(template.Kind),
            $"{template.DisplayName} Copy",
            Pcc,
            usesDisplayNameTlk,
            title: "Clone galaxy map object",
            confirmButtonText: "Clone");
        if (dialog.ShowDialog() != true)
        {
            return;
        }
        string label = dialog.ObjectName;
        int displayNameStringRef = dialog.DisplayNameStringRef;

        ExportEntry clone = null;
        bool parentReferencesAdded = false;
        _suppressPackageRefresh = true;
        try
        {
            clone = EntryCloner.CloneEntry(template.Export, incrementIndex: true, newParentUIndex: parent.Export.UIndex);
            clone.ObjectName = Pcc.GetNextIndexedName(MakeObjectName(label, template.Kind));
            PropertyCollection cloneProperties = clone.GetProperties();
            ResetClonedObjectProperties(cloneProperties, template.Kind, Pcc.Game);
            int ordinal = parent.Children.Count(child => !child.IsImplicitStar);
            if (template.Kind == SFXGalaxyNodeKind.WarAsset)
            {
                AddSerializedProperty(cloneProperties, clone, new StrProperty(label, "AssetName"));
            }
            AddSerializedProperty(cloneProperties, clone,
                new IntProperty(Math.Clamp(256 + ordinal * 73 % 640, 0, MapExtent), "PosX"));
            AddSerializedProperty(cloneProperties, clone,
                new IntProperty(Math.Clamp(300 + ordinal * 109 % 560, 0, MapExtent), "PosY"));
            if (usesDisplayNameTlk)
            {
                AddSerializedProperty(cloneProperties, clone, new StringRefProperty(displayNameStringRef, "DisplayName"));
            }
            CloneOwnedSubExports(template.Export, clone, cloneProperties);
            clone.WriteProperties(cloneProperties);
            AddChildReferences(parent, clone);
            parentReferencesAdded = true;
            int currentIndex = CurrentNode?.Export.UIndex ?? parent.Export.UIndex;
            RebuildHierarchy(currentIndex, clone.UIndex);
            SynchronizeCompanionFromAuthoritative(fullHierarchy: true, changedExports: null, showErrors: false);
            if (_nodesByUIndex.TryGetValue(clone.UIndex, out SFXGalaxyNode created))
            {
                SelectTreeNode(created);
            }
        }
        catch (Exception exception)
        {
            if (clone is not null)
            {
                if (parentReferencesAdded)
                {
                    RemoveChildReferences(parent.Export, clone);
                }
                EntryPruner.TrashEntryAndDescendants(clone);
            }
            MessageBox.Show(this, $"Could not clone this object:\n\n{exception.Message}", "SFXGalaxy Editor",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _suppressPackageRefresh = false;
        }
    }

    private static void ResetClonedObjectProperties(PropertyCollection properties, SFXGalaxyNodeKind kind, MEGame game)
    {
        string[] arrayNames = game == MEGame.LE2
            ? kind switch
            {
                SFXGalaxyNodeKind.Cluster => ["Systems", "RelayConnections"],
                SFXGalaxyNodeKind.System => ["Planets"],
                SFXGalaxyNodeKind.Planet or SFXGalaxyNodeKind.AsteroidBelt or SFXGalaxyNodeKind.Anomaly => ["Features"],
                _ => []
            }
            : kind switch
            {
                SFXGalaxyNodeKind.Cluster => ["Children", "Systems", "RelayConnections"],
                SFXGalaxyNodeKind.System => ["Children", "Planets"],
                SFXGalaxyNodeKind.Planet or SFXGalaxyNodeKind.AsteroidBelt or SFXGalaxyNodeKind.Anomaly => ["Children", "Features"],
                _ => []
            };
        foreach (string arrayName in arrayNames)
        {
            properties.GetProp<ArrayProperty<ObjectProperty>>(arrayName)?.Clear();
        }
    }

    private void CloneOwnedSubExports(ExportEntry template, ExportEntry clone, PropertyCollection cloneProperties)
    {
        foreach (string propertyName in new[] { "Appearance", "PlanetMaterial", "CloudMaterial" })
        {
            if (cloneProperties.GetProp<ObjectProperty>(propertyName)?.ResolveToEntry(Pcc) is not ExportEntry owned
                || owned.Parent != template || owned.IsDefaultObject || owned.IsTrash())
            {
                continue;
            }
            ExportEntry ownedClone = EntryCloner.CloneEntry(owned, incrementIndex: true, newParentUIndex: clone.UIndex);
            cloneProperties.AddOrReplaceProp(new ObjectProperty(ownedClone, propertyName));
        }
    }

    private static void AddChildReferences(SFXGalaxyNode parent, ExportEntry child)
    {
        PropertyCollection parentProperties = parent.Export.GetProperties();
        if (parent.Export.Game == MEGame.LE2)
        {
            string typedArrayName = GetLE2ChildArrayName(parent.Kind);
            ArrayProperty<ObjectProperty> typed = GetOrCreateSerializedObjectArray(parent.Export, parentProperties, typedArrayName);
            if (typed.All(reference => reference.Value != child.UIndex))
            {
                typed.Add(new ObjectProperty(child));
            }
            parent.Export.WriteProperties(parentProperties);
            return;
        }

        // Preserve the existing LE3 behavior: Children owns the hierarchy while the typed arrays
        // remain sparse tables indexed by the game's table IDs.
        ArrayProperty<ObjectProperty> children = GetOrCreateSerializedObjectArray(parent.Export, parentProperties, "Children");
        if (children.All(reference => reference.Value != child.UIndex))
        {
            children.Add(new ObjectProperty(child));
        }
        string le3TypedArrayName = parent.Kind switch
        {
            SFXGalaxyNodeKind.Galaxy when child.IsA("SFXCluster") => "Clusters",
            SFXGalaxyNodeKind.Cluster when child.IsA("SFXSystem") => "Systems",
            // LE3's Planets array is really the table for every SFXSystemLevelObject,
            // including relays, depots, Reapers, and anomalies—not only BioPlanet.
            SFXGalaxyNodeKind.System => "Planets",
            _ => null
        };
        if (le3TypedArrayName is not null)
        {
            ArrayProperty<ObjectProperty> typed = GetOrCreateSerializedObjectArray(parent.Export, parentProperties, le3TypedArrayName);
            if (typed.All(reference => reference.Value != child.UIndex))
            {
                typed.Add(new ObjectProperty(child));
            }
        }
        parent.Export.WriteProperties(parentProperties);
    }

    private static string GetLE2ChildArrayName(SFXGalaxyNodeKind parentKind) => parentKind switch
    {
        SFXGalaxyNodeKind.Galaxy => "Clusters",
        SFXGalaxyNodeKind.Cluster => "Systems",
        SFXGalaxyNodeKind.System => "Planets",
        SFXGalaxyNodeKind.Planet or SFXGalaxyNodeKind.AsteroidBelt or SFXGalaxyNodeKind.Anomaly => "Features",
        _ => throw new InvalidOperationException($"{parentKind} cannot contain an LE2 galaxy map child.")
    };

    private static ArrayProperty<ObjectProperty> GetOrCreateSerializedObjectArray(ExportEntry owner,
        PropertyCollection properties, string propertyName)
    {
        if (GlobalUnrealObjectInfo.GetPropertyInfo(owner.Game, propertyName, owner.ClassName, containingExport: owner) is null)
        {
            throw new InvalidOperationException($"{propertyName} is not a serialized {owner.ClassName} property in {owner.Game} metadata.");
        }
        ArrayProperty<ObjectProperty> array = properties.GetProp<ArrayProperty<ObjectProperty>>(propertyName);
        if (array is null)
        {
            array = new ArrayProperty<ObjectProperty>(propertyName);
            properties.Add(array);
        }
        return array;
    }

    private void DeleteSelected()
    {
        if (SelectedNode is not { Parent: not null, IsImplicitStar: false } target)
        {
            return;
        }
        int descendantCount = target.SelfAndDescendants().Count(node => !node.IsImplicitStar) - 1;
        string detail = descendantCount > 0 ? $" and its {descendantCount} descendant objects" : string.Empty;
        if (MessageBox.Show(this, $"Delete {target.DisplayName}{detail}?\n\nThe exports will be moved to the package Trash tree.",
                "Delete galaxy map object", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }

        SFXGalaxyNode parent = target.Parent;
        _suppressPackageRefresh = true;
        try
        {
            if (target.Kind == SFXGalaxyNodeKind.Cluster)
            {
                foreach (SFXGalaxyNode sibling in parent.Children.Where(node => node.Kind == SFXGalaxyNodeKind.Cluster && node != target).ToList())
                {
                    if (sibling.RelayConnectionUIndexes.Contains(target.Export.UIndex)
                        || HasRelayConnection(sibling.Export, target.Export.UIndex))
                    {
                        WriteRelayReference(sibling.Export, target.Export, false);
                    }
                }
            }
            RemoveChildReferences(parent.Export, target.Export);
            EntryPruner.TrashEntryAndDescendants(target.Export);
            RebuildHierarchy(parent.Export.UIndex, parent.Export.UIndex);
            SynchronizeCompanionFromAuthoritative(fullHierarchy: true, changedExports: null, showErrors: false);
        }
        finally
        {
            _suppressPackageRefresh = false;
        }
    }

    private static void RemoveChildReferences(ExportEntry parent, ExportEntry child)
    {
        PropertyCollection properties = parent.GetProperties();
        if (parent.Game == MEGame.LE2)
        {
            foreach (string arrayName in new[] { "Clusters", "Systems", "Planets", "Features" })
            {
                if (properties.GetProp<ArrayProperty<ObjectProperty>>(arrayName) is not { } array) continue;
                foreach (ObjectProperty reference in array.Where(reference => reference.Value == child.UIndex))
                {
                    reference.Value = 0;
                }
            }
            parent.WriteProperties(properties);
            return;
        }
        foreach (string arrayName in new[] { "Children" })
        {
            if (properties.GetProp<ArrayProperty<ObjectProperty>>(arrayName) is not { } array) continue;
            for (int i = array.Count - 1; i >= 0; i--)
            {
                if (array[i].Value == child.UIndex) array.RemoveAt(i);
            }
        }
        foreach (string arrayName in new[] { "Clusters", "Systems", "Planets", "Features" })
        {
            if (properties.GetProp<ArrayProperty<ObjectProperty>>(arrayName) is not { } array) continue;
            foreach (ObjectProperty reference in array.Where(reference => reference.Value == child.UIndex))
            {
                reference.Value = 0;
            }
        }
        parent.WriteProperties(properties);
    }

    private SFXGalaxyNode FindCreationParent(SFXGalaxyNodeKind kind) => kind switch
    {
        SFXGalaxyNodeKind.Cluster => _rootNode,
        SFXGalaxyNodeKind.System => FindContextNode(SFXGalaxyNodeKind.Cluster),
        SFXGalaxyNodeKind.Feature or SFXGalaxyNodeKind.WarAsset =>
            FindContextNode(SFXGalaxyNodeKind.Planet, SFXGalaxyNodeKind.Anomaly, SFXGalaxyNodeKind.AsteroidBelt),
        _ => FindContextNode(SFXGalaxyNodeKind.System)
    };

    private SFXGalaxyNode FindContextNode(params SFXGalaxyNodeKind[] kinds)
    {
        for (SFXGalaxyNode node = SelectedNode ?? CurrentNode; node is not null; node = node.Parent)
        {
            if (kinds.Contains(node.Kind)) return node;
        }
        for (SFXGalaxyNode node = CurrentNode; node is not null; node = node.Parent)
        {
            if (kinds.Contains(node.Kind)) return node;
        }
        return null;
    }

    private static string CreationParentMessage(SFXGalaxyNodeKind kind) => kind switch
    {
        SFXGalaxyNodeKind.System => "Select a cluster before adding a system.",
        SFXGalaxyNodeKind.Feature => "Select a planet, asteroid belt, or anomaly before adding a scannable feature.",
        SFXGalaxyNodeKind.WarAsset => "Select a planet, asteroid belt, or anomaly before adding a war asset.",
        SFXGalaxyNodeKind.Cluster => "Open an SFXGalaxy package before adding a cluster.",
        _ => "Select a system before adding this object."
    };

    private void UpdateStatus()
    {
        if (Pcc is null)
        {
            StatusText = "Launch the LE1 editor or choose LE2/LE3 highest-mounted galaxy map files to begin.";
            return;
        }
        string path = CurrentNode is null ? string.Empty : string.Join(" › ", GetPath(CurrentNode).Select(node => node.DisplayName));
        string selection = SelectedNode is null ? string.Empty : $"  |  Selected: {SelectedNode.DisplayName} ({SelectedNode.PosX}, {SelectedNode.PosY})";
        StatusText = $"{Path.GetFileName(Pcc.FilePath)}  |  {path}{selection}  |  {CompanionSyncStatus}";
    }

    private static IEnumerable<SFXGalaxyNode> GetPath(SFXGalaxyNode node)
    {
        Stack<SFXGalaxyNode> path = new();
        for (; node is not null; node = node.Parent) path.Push(node);
        return path;
    }

    private void SelectTreeNode(SFXGalaxyNode node)
    {
        if (HierarchyTree is null || node is null)
        {
            return;
        }
        int expectedGeneration = _packageLoadGeneration;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (_packageLoadGeneration != expectedGeneration || !ReferenceEquals(SelectedNode, node))
            {
                return;
            }
            TreeViewItem container = ExpandAndFindTreeViewItem(node);
            if (container is not null)
            {
                container.IsSelected = true;
                container.BringIntoView();
            }
        }));
    }

    private TreeViewItem ExpandAndFindTreeViewItem(SFXGalaxyNode node)
    {
        ItemsControl currentParent = HierarchyTree;
        TreeViewItem currentItem = null;
        foreach (SFXGalaxyNode segment in GetPath(node))
        {
            currentParent.ApplyTemplate();
            currentParent.UpdateLayout();
            currentItem = currentParent.ItemContainerGenerator.ContainerFromItem(segment) as TreeViewItem;
            if (currentItem is null)
            {
                return null;
            }
            if (segment != node)
            {
                currentItem.IsExpanded = true;
                currentParent = currentItem;
            }
        }
        return currentItem;
    }

    public override void HandleUpdate(List<PackageUpdate> updates)
    {
        if (_suppressPackageRefresh || Pcc is null)
        {
            return;
        }
        List<PackageUpdate> exportUpdates = updates.Where(update => update.Change.HasFlag(PackageChange.Export)).ToList();
        if (exportUpdates.Count == 0)
        {
            return;
        }
        foreach (PackageUpdate update in exportUpdates.Where(update => update.Index > 0))
        {
            _pendingCompanionSyncUIndexes.Add(update.Index);
        }
        _pendingCompanionFullSync |= exportUpdates.Any(update =>
            update.Change.HasFlag(PackageChange.Add) || update.Change.HasFlag(PackageChange.Remove));
        if (_refreshQueued)
        {
            return;
        }
        _refreshQueued = true;
        int expectedGeneration = _packageLoadGeneration;
        IMEPackage expectedPcc = Pcc;
        int currentIndex = CurrentNode?.Export?.UIndex ?? 0;
        int selectedIndex = SelectedNode?.Export?.UIndex ?? 0;
        bool selectedWasStar = SelectedNode?.IsImplicitStar == true;
        int editableExportIndex = (EditableExportCombo?.SelectedItem as SFXGalaxyEditableExport)?.Export.UIndex ?? 0;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _refreshQueued = false;
            if (Pcc is null || !ReferenceEquals(Pcc, expectedPcc) || _packageLoadGeneration != expectedGeneration)
            {
                _pendingCompanionSyncUIndexes.Clear();
                _pendingCompanionFullSync = false;
                return;
            }
            List<ExportEntry> changedExports = _pendingCompanionSyncUIndexes
                .Where(index => Pcc.IsUExport(index))
                .Select(index => Pcc.GetUExport(index))
                .Where(export => export is not null)
                .ToList();
            bool fullSync = _pendingCompanionFullSync;
            _pendingCompanionSyncUIndexes.Clear();
            _pendingCompanionFullSync = false;
            if (changedExports.Any(export => export.IsA("Texture2D")))
            {
                _backgroundTextureCache.Clear();
            }
            RebuildHierarchy(currentIndex, selectedIndex, selectedWasStar, editableExportIndex);
            SynchronizeCompanionFromAuthoritative(fullSync, changedExports, showErrors: false);
        }));
    }

    public void PropogateRecentsChange(string propogationToolSource, IEnumerable<RecentsControl.RecentItem> newRecents) =>
        RecentsController.PropogateRecentsChange(false, newRecents);

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        string[] files = e.Data.GetData(DataFormats.FileDrop) as string[];
        if (files is not { Length: 1 } || !files[0].EndsWith(".pcc", StringComparison.OrdinalIgnoreCase))
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
        }
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop)
            && e.Data.GetData(DataFormats.FileDrop) is string[] { Length: 1 } files
            && files[0].EndsWith(".pcc", StringComparison.OrdinalIgnoreCase))
        {
            LoadFile(files[0]);
        }
    }

    private static string KindName(SFXGalaxyNodeKind kind) => kind switch
    {
        SFXGalaxyNodeKind.AsteroidBelt => "Asteroid Belt",
        SFXGalaxyNodeKind.MassRelay => "Mass Relay",
        SFXGalaxyNodeKind.FuelDepot => "Fuel Depot",
        SFXGalaxyNodeKind.Feature => "Scannable Feature",
        SFXGalaxyNodeKind.WarAsset => "War Asset",
        _ => kind.ToString()
    };

    private static string ObjectNoun(int count) => count == 1 ? "object" : "objects";
    private static double MarkerSize(SFXGalaxyNode node) => node.Kind switch
    {
        SFXGalaxyNodeKind.Star => 42,
        SFXGalaxyNodeKind.Cluster => 28,
        SFXGalaxyNodeKind.System => 24,
        SFXGalaxyNodeKind.Planet => 22,
        SFXGalaxyNodeKind.AsteroidBelt => 15,
        _ => 18
    };
}
