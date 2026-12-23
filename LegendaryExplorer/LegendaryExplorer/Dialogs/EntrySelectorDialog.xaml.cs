using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using LegendaryExplorer.Misc;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.Tools.Sequence_Editor;
using LegendaryExplorer.Tools.TlkManagerNS;
using LegendaryExplorer.UserControls.ExportLoaderControls;
using LegendaryExplorer.UserControls.ExportLoaderControls.Soundpanel;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Sound.Wwise;
using LegendaryExplorerCore.Unreal;

namespace LegendaryExplorer.Dialogs
{
    /// <summary>
    /// A dialog for selecting entries (imports and/or exports) from a package file.
    /// Provides filtering capabilities and support for optional package root selection.
    /// </summary>
    public partial class EntrySelector : NotifyPropertyChangedWindowBase, IDisposable
    {
        /// <summary>
        /// Flags indicating which types of entries can be selected in the dialog.
        /// </summary>
        [Flags]
        public enum SupportedTypes
        {
            /// <summary>Only export entries can be selected.</summary>
            Exports = 1,
            /// <summary>Only import entries can be selected.</summary>
            Imports = 2,
            /// <summary>Both export and import entries can be selected.</summary>
            ExportsAndImports = 3
        }

        /// <summary>
        /// The package file from which entries are loaded.
        /// </summary>
        private IMEPackage Pcc;

        /// <summary>
        /// Optional provider used by selectors whose entries are too expensive to load until the user searches.
        /// </summary>
        private Func<string, IEnumerable<object>> ItemSearch;

        private FrameworkElement ItemPreview;
        private Action<object> ItemPreviewSelectionChanged;
        private bool PreviewOnly;

        public string AcceptButtonText => PreviewOnly ? "Close" : "OK";
        public Visibility CancelButtonVisibility => PreviewOnly ? Visibility.Collapsed : Visibility.Visible;

        /// <summary>
        /// Optional filter applied when the dialog opens. The user can disable it to see every valid entry.
        /// </summary>
        private Predicate<IEntry> InitialEntryFilter;

        private SequenceEditorWPF SequencePreviewEditor;
        private bool SequencePreviewSelectionPending;
        private bool SynchronizingSequencePreviewSelection;
        private TextureViewerExportLoader TexturePreviewViewer;
        private TextBlock TexturePreviewHeader;
        private PackageCache TexturePreviewPackageCache;
        private Task TexturePreviewResolutionTask = Task.CompletedTask;
        private int TexturePreviewRequestVersion;
        private MeshRenderer MeshPreviewRenderer;
        private TextBlock MeshPreviewHeader;
        private TextBlock MeshPreviewMessage;
        private PackageCache MeshPreviewPackageCache;
        private Task MeshPreviewResolutionTask = Task.CompletedTask;
        private int MeshPreviewRequestVersion;
        private Soundpanel AudioPreviewPlayer;
        private TextBlock AudioPreviewHeader;
        private TextBlock AudioPreviewMessage;
        private PackageCache AudioPreviewPackageCache;
        private Task AudioPreviewResolutionTask = Task.CompletedTask;
        private int AudioPreviewRequestVersion;
        private GridLength AudioPreviewColumnWidth = new(2, GridUnitType.Star);
        private bool AudioPreviewPaneSized;
        private readonly Dictionary<(IMEPackage Package, int StringRef), string> WwiseTlkSubtitleCache = new();
        private readonly Dictionary<IEntry, TreeViewEntry> EntrySubtitles = new();
        private bool SubtitleFilterRefreshPending;
        private bool UpdatingClassFilters;
        private const string AllClassesLabel = "All classes";
        private readonly Dictionary<IEntry, EntrySelectorTreeNode> TreeNodes = new();
        private readonly Dictionary<IMEPackage, EntrySelectorTreeNode> TreePackageRoots = new();
        private readonly Dictionary<object, EntrySelectorTreeNode> TreeOptionNodes = new();
        private HashSet<EntrySelectorTreeNode> ActiveTreeNodes = new();
        private bool SelectorInitialized;
        private bool SynchronizingTreeSelection;

        public ObservableCollectionExtended<EntrySelectorTreeNode> TreeEntries { get; } = new();
        private bool HasPackageEntries => AllEntriesList.OfType<IEntry>().Any();
        private bool IsTreeViewActive => UseTreeView && HasPackageEntries;
        public Visibility ViewSelectionVisibility => HasPackageEntries ? Visibility.Visible : Visibility.Collapsed;
        public Visibility TreeViewVisibility => IsTreeViewActive ? Visibility.Visible : Visibility.Collapsed;
        public Visibility ListViewVisibility => IsTreeViewActive ? Visibility.Collapsed : Visibility.Visible;

        private bool useTreeView = Settings.EntrySelector_UseTreeView;
        public bool UseTreeView
        {
            get => useTreeView;
            set
            {
                if (!SelectorInitialized || !SetProperty(ref useTreeView, value))
                {
                    return;
                }

                Settings.EntrySelector_UseTreeView = value;
                UpdateEntryViews();
                ScrollSelectionIntoView();
            }
        }

        private EntrySelectorTreeNode selectedTreeNode;
        public EntrySelectorTreeNode SelectedTreeNode
        {
            get => selectedTreeNode;
            set => SetProperty(ref selectedTreeNode, value);
        }

        public ObservableCollectionExtended<string> AvailableClasses { get; } = new();

        public Visibility ClassFilterVisibility => AvailableClasses.Count > 1 ? Visibility.Visible : Visibility.Collapsed;

        private string selectedClass = AllClassesLabel;
        public string SelectedClass
        {
            get => selectedClass;
            set
            {
                if (!UpdatingClassFilters && SetProperty(ref selectedClass, value ?? AllClassesLabel))
                {
                    UpdateFilteredEntries();
                }
            }
        }

        public Visibility ItemSearchVisibility => ItemSearch is null ? Visibility.Collapsed : Visibility.Visible;

        public Visibility ShowAllEntriesOptionVisibility => InitialEntryFilter is null ? Visibility.Collapsed : Visibility.Visible;

        public string ShowAllEntriesOptionLabel { get; private set; }

        private bool showAllEntries;
        public bool ShowAllEntries
        {
            get => showAllEntries;
            set
            {
                if (SetProperty(ref showAllEntries, value))
                {
                    UpdateFilteredEntries();
                }
            }
        }
        
        /// <summary>
        /// Gets the collection of all entries available for selection, filtered by the provided predicate.
        /// </summary>
        public ObservableCollectionExtended<object> AllEntriesList { get; } = new();

        public ObservableCollectionExtended<object> FilteredEntriesList { get; } = new();

        private string searchText;
        public string SearchText
        {
            get => searchText;
            set
            {
                if (SetProperty(ref searchText, value))
                {
                    if (ItemSearch is null)
                    {
                        UpdateFilteredEntries();
                    }
                }
            }
        }

        private string itemFilterText;
        public string ItemFilterText
        {
            get => itemFilterText;
            set
            {
                if (SetProperty(ref itemFilterText, value) && ItemSearch is not null)
                {
                    UpdateFilteredEntries();
                }
            }
        }

        public string ItemFilterHelpText => "Filter current results by string ID, TLK name, or text";

        private object selectedEntryItem;
        public object SelectedEntryItem
        {
            get => selectedEntryItem;
            set
            {
                if (!SetProperty(ref selectedEntryItem, value))
                {
                    return;
                }

                if (!SynchronizingSequencePreviewSelection && value is ExportEntry export)
                {
                    SequencePreviewEditor?.FocusReadOnlyPreviewObject(export);
                }

                if (ItemPreview is not null)
                {
                    ItemPreviewSelectionChanged?.Invoke(value);
                }
                else
                {
                    UpdateTexturePreview(value as IEntry);
                    UpdateMeshPreview(value as IEntry);
                    UpdateAudioPreview(value as IEntry);
                }
                SynchronizeTreeSelection();
            }
        }

        /// <summary>
        /// Instantiates a EntrySelectorDialog WPF dialog
        /// </summary>
        /// <param name="owner">WPF owning window. Used for centering. Set to null if the calling window is not WPF based</param>
        /// <param name="pcc">Package file to load entries from</param>
        /// <param name="supportedInputTypes">Supported selection types</param>
        /// <param name="directionsText">Optional custom text to display as directions to the user</param>
        /// <param name="entryPredicate">A predicate to narrow the displayed entries</param>
        /// <param name="supportRootSelection">Whether to include a special option in the selection list</param>
        /// <param name="rootSelectionLabel">Label for the special option when <paramref name="supportRootSelection"/> is true</param>
        private EntrySelector(Window owner, IMEPackage pcc, SupportedTypes supportedInputTypes, string directionsText = null,
            Predicate<IEntry> entryPredicate = null, bool supportRootSelection = false,
            string rootSelectionLabel = "[Package root]", string searchHelpText = null,
            Predicate<IEntry> initialEntryFilter = null, string showAllEntriesOptionLabel = null,
            ExportEntry sequencePreview = null, bool texturePreview = false, bool meshPreview = false)
        {
            this.Pcc = pcc;
            this.SupportedInputTypes = supportedInputTypes;
            this.DirectionsTextOverride = directionsText;
            this.SearchHelpTextOverride = searchHelpText;
            InitialEntryFilter = initialEntryFilter;
            ShowAllEntriesOptionLabel = showAllEntriesOptionLabel ?? "Show full list";

            var allEntriesBuilding = new List<object>();
            if (SupportedInputTypes.HasFlag(SupportedTypes.Imports))
            {
                for (int i = Pcc.Imports.Count - 1; i >= 0; i--)
                {
                    if (entryPredicate?.Invoke(Pcc.Imports[i]) ?? true)
                    {
                        allEntriesBuilding.Add(Pcc.Imports[i]);
                    }
                }
            }
            if (SupportedInputTypes.HasFlag(SupportedTypes.Exports))
            {
                foreach (ExportEntry exp in Pcc.Exports)
                {
                    if (entryPredicate?.Invoke(exp) ?? true)
                    {
                        allEntriesBuilding.Add(exp);
                    }
                }
            }

            if (supportRootSelection)
            {
                allEntriesBuilding.Insert(0, rootSelectionLabel);
            }
            AllEntriesList.ReplaceAll(allEntriesBuilding);
            Owner = owner;
            DataContext = this;
            LoadCommands();
            InitializeComponent();
            InitializeEntryViews();
            InitializeSequencePreview(sequencePreview);
            InitializeTexturePreview(texturePreview);
            InitializeMeshPreview(meshPreview);
            InitializeAudioPreview();
            UpdateFilteredEntries();
            EntrySearchTextBox.Focus();
        }

        private void ShowPreviewPane(GridLength previewWidth, bool resizeWindow = true)
        {
            PreviewSplitterColumn.Width = new GridLength(5);
            PreviewColumn.Width = previewWidth;
            PreviewSplitter.Visibility = Visibility.Visible;
            PreviewHost.Visibility = Visibility.Visible;
            if (!resizeWindow)
            {
                return;
            }

            Width = Math.Min(1600, Math.Max(1000, SystemParameters.WorkArea.Width - 80));
            Height = Math.Min(800, Math.Max(600, SystemParameters.WorkArea.Height - 80));
            MinWidth = Math.Min(1000, Width);
            MinHeight = Math.Min(600, Height);
        }

        /// <summary>
        /// Hosts a caller-owned preview and reports the selection already established by the selector.
        /// The caller remains responsible for the preview's resources and asynchronous loading.
        /// </summary>
        internal void ConfigureItemPreview<T>(FrameworkElement preview, Action<T> previewSelectionChanged,
            bool previewOnly = false) where T : class
        {
            ArgumentNullException.ThrowIfNull(preview);
            ConfigurePreviewOnly(previewOnly);
            ItemPreview = preview;
            ItemPreviewSelectionChanged = previewSelectionChanged is null ? null : item => previewSelectionChanged(item as T);
            ShowPreviewPane(new GridLength(3, GridUnitType.Star));
            PreviewHost.Content = preview;
            ItemPreviewSelectionChanged?.Invoke(SelectedEntryItem);
        }

        private void ConfigurePreviewOnly(bool previewOnly)
        {
            PreviewOnly = previewOnly;
            if (previewOnly)
                Title = "Preview";
            OnPropertyChanged(nameof(AcceptButtonText));
            OnPropertyChanged(nameof(CancelButtonVisibility));
            CommandManager.InvalidateRequerySuggested();
        }

        private void InitializeSequencePreview(ExportEntry sequencePreview)
        {
            if (sequencePreview is null)
            {
                return;
            }

            ShowPreviewPane(new GridLength(5, GridUnitType.Star));

            SequencePreviewEditor = new SequenceEditorWPF(enableRecents: false);
            PreviewHost.Content = SequencePreviewEditor.TakeReadOnlyPreviewContent(
                SynchronizeEntrySelectionFromSequencePreview,
                ApplySequencePreviewSelection);
            SequencePreviewEditor.LoadEmbeddedPackage(Pcc, sequencePreview);
        }

        private void InitializeTexturePreview(bool texturePreview)
        {
            if (!texturePreview)
            {
                return;
            }

            ShowPreviewPane(new GridLength(3, GridUnitType.Star));
            TexturePreviewPackageCache = new PackageCache();
            TexturePreviewViewer = new TextureViewerExportLoader
            {
                ViewerModeOnly = true
            };
            TexturePreviewHeader = new TextBlock
            {
                Text = "Texture preview",
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 0, 8),
                TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = "The currently selected texture"
            };

            var previewPanel = new DockPanel();
            DockPanel.SetDock(TexturePreviewHeader, Dock.Top);
            previewPanel.Children.Add(TexturePreviewHeader);
            previewPanel.Children.Add(TexturePreviewViewer);
            PreviewHost.Content = previewPanel;
            SetTexturePreviewMessage("Select a texture to preview");
        }

        private void UpdateTexturePreview(IEntry entry)
        {
            if (TexturePreviewViewer is null)
            {
                return;
            }

            int requestVersion = Interlocked.Increment(ref TexturePreviewRequestVersion);
            TexturePreviewViewer.UnloadExport();
            TexturePreviewHeader.Text = entry is null
                ? "Texture preview"
                : $"Texture preview — {entry.InstancedFullPath}";
            TexturePreviewHeader.ToolTip = entry?.InstancedFullPath ?? "The currently selected texture";

            if (entry is null)
            {
                SetTexturePreviewMessage("No texture selected");
                return;
            }

            if (!entry.IsTexture() && entry.ClassName != "TextureCube")
            {
                SetTexturePreviewMessage("The selected entry is not a previewable texture");
                return;
            }

            if (entry is ExportEntry textureExport && textureExport.IsTexture())
            {
                LoadTexturePreview(textureExport);
                return;
            }

            SetTexturePreviewMessage("Loading texture preview…");
            PackageCache packageCache = TexturePreviewPackageCache;
            Task<(ExportEntry texture, string error)> resolutionTask = TexturePreviewResolutionTask.ContinueWith(
                _ => ResolveTexturePreview(entry, packageCache, requestVersion),
                TaskScheduler.Default);
            TexturePreviewResolutionTask = resolutionTask;
            resolutionTask.ContinueWithOnUIThread(task =>
            {
                if (disposedValue || requestVersion != TexturePreviewRequestVersion)
                {
                    return;
                }

                if (task.IsFaulted)
                {
                    SetTexturePreviewMessage($"Could not load texture preview: {task.Exception?.GetBaseException().Message}");
                }
                else if (task.Result.texture is null)
                {
                    SetTexturePreviewMessage(task.Result.error ?? "Could not resolve the selected texture");
                }
                else
                {
                    LoadTexturePreview(task.Result.texture);
                }
            });
        }

        private (ExportEntry texture, string error) ResolveTexturePreview(
            IEntry entry, PackageCache packageCache, int requestVersion)
        {
            try
            {
                if (requestVersion != Volatile.Read(ref TexturePreviewRequestVersion))
                {
                    return (null, null);
                }

                ExportEntry textureExport = entry switch
                {
                    ExportEntry export => export,
                    ImportEntry import when EntryImporter.TryResolveImport(import, out ExportEntry resolved, cache: packageCache) => resolved,
                    _ => null
                };
                if (textureExport is null)
                {
                    return (null, "Could not resolve the selected texture import");
                }

                if (textureExport.ClassName == "TextureCube")
                {
                    ExportEntry cubeFace = textureExport.GetProperty<ObjectProperty>("FacePosX")?
                        .ResolveToExport(textureExport.FileRef, packageCache);
                    return cubeFace?.IsTexture() == true
                        ? (cubeFace, null)
                        : (null, "Could not resolve the TextureCube's positive-X face");
                }

                return textureExport.IsTexture()
                    ? (textureExport, null)
                    : (null, "The resolved entry is not a previewable texture");
            }
            catch (Exception exception)
            {
                return (null, $"Could not load texture preview: {exception.Message}");
            }
        }

        private void LoadTexturePreview(ExportEntry textureExport)
        {
            SetTexturePreviewMessage("Loading texture preview…");
            TexturePreviewViewer.LoadExport(textureExport);
        }

        private void SetTexturePreviewMessage(string message)
        {
            TexturePreviewViewer.CannotShowTextureText = message;
            TexturePreviewViewer.CannotShowTextureTextVisibility = Visibility.Visible;
        }

        private void InitializeMeshPreview(bool forceMeshPreview = false)
        {
            if (MeshPreviewRenderer is not null
                || SequencePreviewEditor is not null
                || TexturePreviewViewer is not null
                || AudioPreviewPlayer is not null)
            {
                return;
            }

            IEntry[] entries = [.. AllEntriesList.OfType<IEntry>()];
            if (!forceMeshPreview
                && (entries.Length == 0 || entries.Any(entry => !IsMeshPreviewEntry(entry))))
            {
                return;
            }

            ShowPreviewPane(new GridLength(4, GridUnitType.Star));
            MeshPreviewPackageCache = new PackageCache();
            MeshPreviewRenderer = new MeshRenderer();
            MeshPreviewRenderer.Loaded += MeshPreviewRenderer_Loaded;
            MeshPreviewHeader = new TextBlock
            {
                Text = "Mesh preview",
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 0, 8),
                TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = "The currently selected mesh"
            };
            MeshPreviewMessage = new TextBlock
            {
                Foreground = SystemColors.GrayTextBrush,
                Margin = new Thickness(0, 0, 0, 8),
                TextWrapping = TextWrapping.Wrap
            };

            var previewPanel = new DockPanel();
            DockPanel.SetDock(MeshPreviewHeader, Dock.Top);
            DockPanel.SetDock(MeshPreviewMessage, Dock.Top);
            previewPanel.Children.Add(MeshPreviewHeader);
            previewPanel.Children.Add(MeshPreviewMessage);
            previewPanel.Children.Add(MeshPreviewRenderer);
            PreviewHost.Content = previewPanel;
            SetMeshPreviewMessage("Select a mesh to preview");
        }

        private static bool IsMeshPreviewEntry(IEntry entry)
            => entry?.ClassName is "SkeletalMesh" or "BioSocketSupermodel" or "StaticMesh" or "FracturedStaticMesh";

        private void MeshPreviewRenderer_Loaded(object sender, RoutedEventArgs e)
        {
            MeshPreviewRenderer?.StartRendering();
        }

        private void UpdateMeshPreview(IEntry entry)
        {
            if (MeshPreviewRenderer is null)
            {
                return;
            }

            int requestVersion = Interlocked.Increment(ref MeshPreviewRequestVersion);
            MeshPreviewRenderer.UnloadExport();
            MeshPreviewHeader.Text = entry is null
                ? "Mesh preview"
                : $"Mesh preview — {entry.InstancedFullPath}";
            MeshPreviewHeader.ToolTip = entry?.InstancedFullPath ?? "The currently selected mesh";

            if (entry is null)
            {
                SetMeshPreviewMessage("No mesh selected");
                return;
            }

            if (!IsMeshPreviewEntry(entry))
            {
                SetMeshPreviewMessage("The selected entry is not a previewable mesh");
                return;
            }

            if (entry is ExportEntry meshExport)
            {
                LoadMeshPreview(meshExport);
                return;
            }

            SetMeshPreviewMessage("Resolving mesh import…");
            PackageCache packageCache = MeshPreviewPackageCache;
            Task<(ExportEntry mesh, string error)> resolutionTask = MeshPreviewResolutionTask.ContinueWith(
                _ => ResolveMeshPreview(entry, packageCache, requestVersion),
                TaskScheduler.Default);
            MeshPreviewResolutionTask = resolutionTask;
            resolutionTask.ContinueWithOnUIThread(task =>
            {
                if (disposedValue || requestVersion != MeshPreviewRequestVersion)
                {
                    return;
                }

                if (task.IsFaulted)
                {
                    SetMeshPreviewMessage($"Could not load mesh preview: {task.Exception?.GetBaseException().Message}");
                }
                else if (task.Result.mesh is null)
                {
                    SetMeshPreviewMessage(task.Result.error ?? "Could not resolve the selected mesh");
                }
                else
                {
                    LoadMeshPreview(task.Result.mesh);
                }
            });
        }

        private (ExportEntry mesh, string error) ResolveMeshPreview(
            IEntry entry, PackageCache packageCache, int requestVersion)
        {
            try
            {
                if (requestVersion != Volatile.Read(ref MeshPreviewRequestVersion))
                {
                    return (null, null);
                }

                ExportEntry meshExport = entry switch
                {
                    ExportEntry export => export,
                    ImportEntry import when EntryImporter.TryResolveImport(import, out ExportEntry resolved,
                        cache: packageCache) => resolved,
                    _ => null
                };
                if (meshExport is null)
                {
                    return (null, "Could not resolve the selected mesh import");
                }

                return IsMeshPreviewEntry(meshExport) && MeshRenderer.CanParseStatic(meshExport)
                    ? (meshExport, null)
                    : (null, "The resolved entry is not a previewable mesh");
            }
            catch (Exception exception)
            {
                return (null, $"Could not load mesh preview: {exception.Message}");
            }
        }

        private void LoadMeshPreview(ExportEntry meshExport)
        {
            if (!MeshRenderer.CanParseStatic(meshExport))
            {
                SetMeshPreviewMessage("The selected entry is not a previewable mesh");
                return;
            }

            SetMeshPreviewMessage(null);
            MeshPreviewRenderer.LoadExport(meshExport);
            MeshPreviewRenderer.InvalidateMeasure();
        }

        private void SetMeshPreviewMessage(string message)
        {
            MeshPreviewMessage.Text = message;
            MeshPreviewMessage.Visibility = string.IsNullOrWhiteSpace(message)
                ? Visibility.Collapsed
                : Visibility.Visible;
        }

        private void InitializeAudioPreview()
        {
            if (AudioPreviewPlayer is not null
                || SequencePreviewEditor is not null
                || TexturePreviewViewer is not null
                || MeshPreviewRenderer is not null
                || !AllEntriesList.OfType<IEntry>().Any(IsWwiseAudioEntry))
            {
                return;
            }

            AudioPreviewPackageCache = new PackageCache();
            AudioPreviewPlayer = new Soundpanel
            {
                MiniPlayerMode = true,
                PlayBackOnlyMode = true,
                GenerateWaveformGraph = true,
                VerticalAlignment = VerticalAlignment.Top
            };
            AudioPreviewHeader = new TextBlock
            {
                Text = "Audio preview",
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 0, 8),
                TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = "The currently selected Wwise audio entry"
            };
            AudioPreviewMessage = new TextBlock
            {
                Foreground = SystemColors.GrayTextBrush,
                Margin = new Thickness(0, 0, 0, 8),
                TextWrapping = TextWrapping.Wrap
            };

            var previewPanel = new DockPanel();
            DockPanel.SetDock(AudioPreviewHeader, Dock.Top);
            DockPanel.SetDock(AudioPreviewMessage, Dock.Top);
            previewPanel.Children.Add(AudioPreviewHeader);
            previewPanel.Children.Add(AudioPreviewMessage);
            previewPanel.Children.Add(AudioPreviewPlayer);
            PreviewHost.Content = previewPanel;
            SetAudioPreviewMessage("Select a WwiseEvent or WwiseStream to preview its audio");
            UpdateAudioPreview(SelectedEntryItem as IEntry);
        }

        private static bool IsWwiseAudioEntry(IEntry entry)
            => entry?.ClassName is "WwiseEvent" or "WwiseStream";

        private void SetAudioPreviewVisibility(bool visible)
        {
            if (visible)
            {
                if (PreviewHost.Visibility != Visibility.Visible)
                {
                    ShowPreviewPane(AudioPreviewColumnWidth, resizeWindow: !AudioPreviewPaneSized);
                    AudioPreviewPaneSized = true;
                }
            }
            else
            {
                if (PreviewHost.Visibility == Visibility.Visible)
                {
                    AudioPreviewColumnWidth = PreviewColumn.Width;
                }

                PreviewHost.Visibility = Visibility.Collapsed;
                PreviewSplitter.Visibility = Visibility.Collapsed;
                PreviewColumn.Width = new GridLength(0);
                PreviewSplitterColumn.Width = new GridLength(0);
            }
        }

        private void UpdateAudioPreview(IEntry entry)
        {
            if (AudioPreviewPlayer is null)
            {
                return;
            }

            int requestVersion = Interlocked.Increment(ref AudioPreviewRequestVersion);
            AudioPreviewPlayer.StopPlaying();
            AudioPreviewPlayer.UnloadExport();
            bool isAudioEntry = IsWwiseAudioEntry(entry);
            SetAudioPreviewVisibility(isAudioEntry);
            if (!isAudioEntry)
            {
                return;
            }

            AudioPreviewHeader.Text = $"Audio preview — {entry.InstancedFullPath}";
            AudioPreviewHeader.ToolTip = entry.InstancedFullPath;

            if (entry is ExportEntry audioExport)
            {
                (ExportEntry resolvedExport, string error) = ResolveAudioPreview(audioExport, null, requestVersion);
                if (resolvedExport is null)
                {
                    SetAudioPreviewMessage(error);
                }
                else
                {
                    LoadAudioPreview(resolvedExport);
                }

                return;
            }

            SetAudioPreviewMessage("Resolving audio import…");
            PackageCache packageCache = AudioPreviewPackageCache;
            Task<(ExportEntry audioExport, string error)> resolutionTask = AudioPreviewResolutionTask.ContinueWith(
                _ => ResolveAudioPreview(entry, packageCache, requestVersion),
                TaskScheduler.Default);
            AudioPreviewResolutionTask = resolutionTask;
            resolutionTask.ContinueWithOnUIThread(task =>
            {
                if (disposedValue || requestVersion != AudioPreviewRequestVersion)
                {
                    return;
                }

                if (task.IsFaulted)
                {
                    SetAudioPreviewMessage($"Could not load audio preview: {task.Exception?.GetBaseException().Message}");
                }
                else if (task.Result.audioExport is null)
                {
                    SetAudioPreviewMessage(task.Result.error ?? "Could not resolve the selected audio import");
                }
                else
                {
                    LoadAudioPreview(task.Result.audioExport);
                }
            });
        }

        private (ExportEntry audioExport, string error) ResolveAudioPreview(
            IEntry entry, PackageCache packageCache, int requestVersion)
        {
            try
            {
                if (requestVersion != Volatile.Read(ref AudioPreviewRequestVersion))
                {
                    return (null, null);
                }

                ExportEntry requestedExport = entry switch
                {
                    ExportEntry export => export,
                    ImportEntry import when packageCache is not null
                                            && EntryImporter.TryResolveImport(import, out ExportEntry resolved,
                                                cache: packageCache) => resolved,
                    _ => null
                };
                if (requestedExport is null)
                {
                    return (null, "Could not resolve the selected audio import");
                }

                if (!IsWwiseAudioEntry(requestedExport))
                {
                    return (null, "The resolved entry is not a WwiseEvent or WwiseStream");
                }

                if (Soundpanel.ResolveAudioExport(requestedExport) is null)
                {
                    return requestedExport.ClassName == "WwiseEvent"
                        ? (null, "Could not resolve a unique WwiseStream referenced by this WwiseEvent")
                        : (null, "The selected WwiseStream cannot be previewed");
                }

                return (requestedExport, null);
            }
            catch (Exception exception)
            {
                return (null, $"Could not load audio preview: {exception.Message}");
            }
        }

        private void LoadAudioPreview(ExportEntry audioExport)
        {
            SetAudioPreviewMessage("Loading audio preview…");
            AudioPreviewPlayer.LoadExport(audioExport);
            SetAudioPreviewMessage(AudioPreviewPlayer.CurrentLoadedExport is null
                ? "Could not load audio for the selected entry"
                : null);
        }

        private void SetAudioPreviewMessage(string message)
        {
            AudioPreviewMessage.Text = message;
            AudioPreviewMessage.Visibility = string.IsNullOrWhiteSpace(message)
                ? Visibility.Collapsed
                : Visibility.Visible;
        }

        private void SynchronizeEntrySelectionFromSequencePreview(ExportEntry entry)
        {
            if (entry is null
                || AllEntriesList.OfType<IEntry>().FirstOrDefault(candidate => candidate.UIndex == entry.UIndex) is not { } selectedEntry)
            {
                return;
            }

            SynchronizingSequencePreviewSelection = true;
            try
            {
                if (!FilteredEntriesList.Contains(selectedEntry))
                {
                    SearchText = string.Empty;
                    ItemFilterText = string.Empty;
                    SelectedClass = AllClassesLabel;
                }

                if (!FilteredEntriesList.Contains(selectedEntry))
                {
                    return;
                }

                SelectedEntryItem = selectedEntry;
                ScrollSelectionIntoView();
            }
            finally
            {
                SynchronizingSequencePreviewSelection = false;
            }
        }

        private void ApplySequencePreviewSelection(ExportEntry entry)
        {
            if (entry is null
                || AllEntriesList.OfType<IEntry>().FirstOrDefault(candidate => candidate.UIndex == entry.UIndex) is not { } selectedEntry)
            {
                return;
            }

            SynchronizeEntrySelectionFromSequencePreview(entry);
            if (!SequencePreviewSelectionPending)
            {
                SequencePreviewSelectionPending = true;
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,
                    new Action(AcceptSelection));
            }
        }

        private EntrySelector(Window owner, Func<string, IEnumerable<object>> itemSearch, string directionsText = null,
            string searchHelpText = null, string windowTitle = null)
        {
            Pcc = null;
            ItemSearch = itemSearch ?? throw new ArgumentNullException(nameof(itemSearch));
            SupportedInputTypes = SupportedTypes.ExportsAndImports;
            DirectionsTextOverride = directionsText;
            SearchHelpTextOverride = searchHelpText;
            Owner = owner;
            DataContext = this;
            LoadCommands();
            InitializeComponent();
            InitializeEntryViews();
            InitializeMeshPreview();
            InitializeAudioPreview();
            UpdateFilteredEntries();
            if (!string.IsNullOrWhiteSpace(windowTitle))
            {
                Title = windowTitle;
            }
            EntrySearchTextBox.Focus();
        }

        private EntrySelector(Window owner, IEnumerable<object> items, string directionsText = null, string searchHelpText = null)
        {
            Pcc = null;
            SupportedInputTypes = SupportedTypes.ExportsAndImports;
            DirectionsTextOverride = directionsText;
            SearchHelpTextOverride = searchHelpText;
            AllEntriesList.ReplaceAll(items ?? []);
            Owner = owner;
            DataContext = this;
            LoadCommands();
            InitializeComponent();
            InitializeEntryViews();
            InitializeMeshPreview();
            InitializeAudioPreview();
            UpdateFilteredEntries();
            EntrySearchTextBox.Focus();
        }

        /// <summary>
        /// Displays an entry selection dialog that includes a "[Package root]" option in addition to entries.
        /// </summary>
        /// <typeparam name="T">The type of entry to select (ExportEntry, ImportEntry, or IEntry)</typeparam>
        /// <param name="owner">WPF owning window for centering. Set to null if the calling window is not WPF based</param>
        /// <param name="pcc">Package file to load entries from</param>
        /// <param name="directionsText">Optional custom text to display as directions to the user</param>
        /// <param name="predicate">Optional predicate to filter the displayed entries</param>
        /// <returns>A tuple indicating whether the package root was selected and the selected entry (null if root was selected or dialog was cancelled)</returns>
        public static (bool selectedPackageRoot, T selectedEntry) GetEntryWithNoOption<T>(Window owner,
            IMEPackage pcc, string directionsText = null, Predicate<T> predicate = null, object defaultItem = null,
            bool selectLastItemByDefault = false, string noOptionLabel = "[Package root]",
            Predicate<T> initialFilterPredicate = null, string showAllEntriesOptionLabel = null,
            ExportEntry sequencePreview = null, bool texturePreview = false,
            bool meshPreview = false) where T : class, IEntry
        {
            SupportedTypes supportedInputTypes = SupportedTypes.ExportsAndImports;
            if (typeof(T) == typeof(ExportEntry))
            {
                supportedInputTypes = SupportedTypes.Exports;
            }
            else if (typeof(T) == typeof(ImportEntry))
            {
                supportedInputTypes = SupportedTypes.Imports;
            }

            Predicate<IEntry> entryPredicate = null;
            if (predicate != null)
            {
                entryPredicate = entry => predicate((T)entry);
            }
            Predicate<IEntry> initialEntryFilter = initialFilterPredicate is null
                ? null
                : entry => initialFilterPredicate((T)entry);
            using var dlg = new EntrySelector(owner, pcc, supportedInputTypes, directionsText, entryPredicate, true,
                noOptionLabel, initialEntryFilter: initialEntryFilter,
                showAllEntriesOptionLabel: showAllEntriesOptionLabel, sequencePreview: sequencePreview,
                texturePreview: texturePreview, meshPreview: meshPreview);
            dlg.SetInitialSelection(defaultItem, selectLastItemByDefault);
            if (dlg.ShowDialog() == true)
            {
                return (dlg.ChoseRoot, dlg.ChosenEntry as T);
            }

            return (false,null); //No option was picked.
        }

        /// <summary>
        /// Displays an entry selection dialog and returns the selected entry.
        /// </summary>
        /// <typeparam name="T">The type of entry to select (ExportEntry, ImportEntry, or IEntry)</typeparam>
        /// <param name="owner">WPF owning window for centering. Set to null if the calling window is not WPF based</param>
        /// <param name="pcc">Package file to load entries from</param>
        /// <param name="directionsText">Optional custom text to display as directions to the user</param>
        /// <param name="predicate">Optional predicate to filter the displayed entries</param>
        /// <param name="defaultItem">Optional entry to pre-select in the dialog</param>
        /// <returns>The selected entry, or null if the dialog was cancelled</returns>
        public static T GetEntry<T>(Window owner, IMEPackage pcc, string directionsText = null,
            Predicate<T> predicate = null, IEntry defaultItem = null, bool selectLastItemByDefault = false,
            Predicate<T> initialFilterPredicate = null, string showAllEntriesOptionLabel = null,
            ExportEntry sequencePreview = null, bool texturePreview = false,
            bool meshPreview = false) where T : class, IEntry
        {
            SupportedTypes supportedInputTypes = SupportedTypes.ExportsAndImports;
            if (typeof(T) == typeof(ExportEntry))
            {
                supportedInputTypes = SupportedTypes.Exports;
            }
            else if (typeof(T) == typeof(ImportEntry))
            {
                supportedInputTypes = SupportedTypes.Imports;
            }

            Predicate<IEntry> entryPredicate = null;
            if (predicate != null)
            {
                entryPredicate = entry => predicate((T)entry);
            }
            Predicate<IEntry> initialEntryFilter = initialFilterPredicate is null
                ? null
                : entry => initialFilterPredicate((T)entry);
            using var dlg = new EntrySelector(owner, pcc, supportedInputTypes, directionsText, entryPredicate,
                initialEntryFilter: initialEntryFilter, showAllEntriesOptionLabel: showAllEntriesOptionLabel,
                sequencePreview: sequencePreview, texturePreview: texturePreview, meshPreview: meshPreview);
            dlg.SetInitialSelection(defaultItem, selectLastItemByDefault);
            if (dlg.ShowDialog() == true)
            {
                return dlg.ChosenEntry as T;
            }

            return null;
        }

        public static T GetItem<T>(Window owner, IEnumerable<T> items, string directionsText = null, T defaultItem = default,
            bool selectLastItemByDefault = false, string searchHelpText = null, FrameworkElement preview = null,
            Action<T> previewSelectionChanged = null, bool previewOnly = false, string windowTitle = null) where T : class
        {
            using var dlg = new EntrySelector(owner, items?.Cast<object>() ?? [], directionsText, searchHelpText);
            dlg.SetInitialSelection(defaultItem, selectLastItemByDefault);
            if (preview is not null)
            {
                dlg.ConfigureItemPreview(preview, previewSelectionChanged, previewOnly);
            }
            else
            {
                dlg.ConfigurePreviewOnly(previewOnly);
            }
            if (!string.IsNullOrWhiteSpace(windowTitle))
                dlg.Title = windowTitle;
            if (dlg.ShowDialog() == true && !previewOnly)
            {
                return dlg.SelectedEntryItem as T;
            }

            return null;
        }

        /// <summary>
        /// Displays an item selector whose list is populated by the supplied search provider.
        /// </summary>
        public static T SearchForItem<T>(Window owner, Func<string, IEnumerable<T>> itemSearch,
            string directionsText = null, string searchHelpText = null, string windowTitle = null) where T : class
        {
            ArgumentNullException.ThrowIfNull(itemSearch);
            using var dlg = new EntrySelector(owner,
                search => itemSearch(search)?.Cast<object>() ?? [], directionsText, searchHelpText, windowTitle);
            if (dlg.ShowDialog() == true)
            {
                return dlg.SelectedEntryItem as T;
            }

            return null;
        }

        /// <summary>
        /// Gets the command for accepting the current selection.
        /// </summary>
        public ICommand OKCommand { get; set; }
        
        private void LoadCommands()
        {
            OKCommand = new GenericCommand(AcceptSelection, CanAcceptSelection);
        }

        /// <summary>
        /// Determines whether the current selection can be accepted.
        /// </summary>
        /// <returns>True if an item is selected; otherwise, false</returns>
        private bool CanAcceptSelection()
        {
            return PreviewOnly || SelectedEntryItem != null && FilteredEntriesList.Contains(SelectedEntryItem);
        }

        /// <summary>
        /// Accepts the current selection and closes the dialog with a positive result.
        /// </summary>
        private void AcceptSelection()
        {
            if (PreviewOnly)
            {
                Close();
                Dispose();
                return;
            }
            DialogResult = true;
            ChosenEntry = SelectedEntryItem as IEntry;
            ChoseRoot = SelectedEntryItem is string;
            Dispose();
        }

        private void SetInitialSelection(object defaultItem, bool selectLastItemByDefault = false)
        {
            SelectedEntryItem = defaultItem is not null && FilteredEntriesList.Contains(defaultItem) ? defaultItem : null;
            if (SelectedEntryItem is null && FilteredEntriesList.Count > 0)
            {
                SelectedEntryItem = selectLastItemByDefault ? FilteredEntriesList[^1] : FilteredEntriesList[0];
            }

            if (SelectedEntryItem is not null)
            {
                ScrollSelectionIntoView();
            }
        }

        private void UpdateFilteredEntries()
        {
            IEnumerable<object> filteredEntries = AllEntriesList;
            if (!ShowAllEntries && InitialEntryFilter is not null)
            {
                filteredEntries = filteredEntries.Where(entry => entry is not IEntry packageEntry
                                                                  || InitialEntryFilter(packageEntry));
            }

            object[] eligibleEntries = filteredEntries.ToArray();
            UpdateClassFilters(eligibleEntries);
            filteredEntries = eligibleEntries;
            if (SelectedClass != AllClassesLabel)
            {
                filteredEntries = filteredEntries.Where(entry => entry is not IEntry packageEntry
                    || string.Equals(packageEntry.ClassName, SelectedClass, StringComparison.OrdinalIgnoreCase));
            }

            string search = (ItemSearch is null ? SearchText : ItemFilterText)?.Trim();
            if (!string.IsNullOrWhiteSpace(search))
            {
                filteredEntries = filteredEntries.Where(entry => EntryMatchesSearch(entry, search));
            }

            object previousSelection = SelectedEntryItem;
            FilteredEntriesList.ReplaceAll(filteredEntries);
            SelectedEntryItem = previousSelection is not null && FilteredEntriesList.Contains(previousSelection)
                ? previousSelection : FilteredEntriesList.FirstOrDefault();
            UpdateEntryViews();
        }

        private void InitializeEntryViews()
        {
            SelectorInitialized = true;
            OnPropertyChanged(nameof(UseTreeView));
        }

        private void UpdateEntryViews()
        {
            OnPropertyChanged(nameof(ViewSelectionVisibility));
            OnPropertyChanged(nameof(TreeViewVisibility));
            OnPropertyChanged(nameof(ListViewVisibility));
            if (IsTreeViewActive)
            {
                RebuildEntryTree();
            }
        }

        private static HashSet<IEntry> GetEntriesWithAncestors(IEnumerable<IEntry> entries)
        {
            var result = new HashSet<IEntry>();
            foreach (IEntry entry in entries)
            {
                for (IEntry current = entry; current is not null && result.Add(current); current = current.Parent)
                {
                }
            }
            return result;
        }

        private void RebuildEntryTree()
        {
            bool wasSynchronizing = SynchronizingTreeSelection;
            SynchronizingTreeSelection = true;
            try
            {
                var candidates = FilteredEntriesList.OfType<IEntry>().ToHashSet();
                HashSet<IEntry> entries = GetEntriesWithAncestors(candidates);
                var children = new Dictionary<EntrySelectorTreeNode, List<EntrySelectorTreeNode>>();
                var roots = new List<EntrySelectorTreeNode>();
                foreach (EntrySelectorTreeNode node in TreeNodes.Values)
                {
                    node.CanSelect = false;
                }

                foreach (IEntry entry in entries)
                {
                    if (!TreeNodes.TryGetValue(entry, out EntrySelectorTreeNode node))
                    {
                        node = new EntrySelectorTreeNode(entry, GetEntrySubtitle(entry));
                        TreeNodes.Add(entry, node);
                    }
                    node.CanSelect = candidates.Contains(entry);
                    children[node] = new List<EntrySelectorTreeNode>();
                }

                foreach (IMEPackage package in candidates.Select(entry => entry.FileRef).Distinct())
                {
                    if (!TreePackageRoots.TryGetValue(package, out EntrySelectorTreeNode root))
                    {
                        root = new EntrySelectorTreeNode(null, label: Path.GetFileName(package.FilePath) ?? "Package")
                        {
                            IsExpanded = true
                        };
                        TreePackageRoots.Add(package, root);
                    }
                    roots.Add(root);
                    children[root] = new List<EntrySelectorTreeNode>();
                }

                foreach (IEntry entry in entries)
                {
                    EntrySelectorTreeNode node = TreeNodes[entry];
                    IEntry parent = entry.Parent;
                    // A malformed outer chain must not create a cyclic visual tree.
                    var ancestors = new HashSet<IEntry> { entry };
                    for (IEntry current = parent; current is not null; current = current.Parent)
                    {
                        if (!ancestors.Add(current))
                        {
                            parent = null;
                            break;
                        }
                    }
                    node.Parent = parent is not null && entries.Contains(parent)
                        ? TreeNodes[parent]
                        : TreePackageRoots[entry.FileRef];
                    children[node.Parent].Add(node);
                }

                foreach (var (node, childNodes) in children)
                {
                    EntrySelectorTreeNode[] sortedChildren = childNodes
                        .OrderBy(child => child.Entry is ExportEntry { ClassName: "World", ObjectName.Name: "TheWorld" }
                            ? 0 : child.Entry is ExportEntry ? 1 : 2)
                        .ThenBy(child => Math.Abs((long)child.Entry.UIndex)).ToArray();
                    UpdateTreeNodeCollection(node.Children, sortedChildren);
                }

                var options = new List<EntrySelectorTreeNode>();
                foreach (object item in FilteredEntriesList.Where(item => item is not IEntry && item is not null))
                {
                    if (!TreeOptionNodes.TryGetValue(item, out EntrySelectorTreeNode option))
                    {
                        option = new EntrySelectorTreeNode(item) { CanSelect = true };
                        TreeOptionNodes.Add(item, option);
                    }
                    options.Add(option);
                }
                ActiveTreeNodes = children.Keys.Concat(options).ToHashSet();
                EntrySelectorTreeNode[] treeRoots = options.Concat(roots).ToArray();
                UpdateTreeNodeCollection(TreeEntries, treeRoots);
            }
            finally
            {
                SynchronizingTreeSelection = wasSynchronizing;
            }
            SynchronizeTreeSelection();
        }

        private static void UpdateTreeNodeCollection(ObservableCollectionExtended<EntrySelectorTreeNode> collection,
            IReadOnlyList<EntrySelectorTreeNode> nodes)
        {
            if (collection.SequenceEqual(nodes))
            {
                return;
            }
            if (collection.Count == 0)
            {
                collection.ReplaceAll(nodes);
                return;
            }

            // Resetting a tree branch discards surviving containers and promotes its selection to the parent.
            var remainingNodes = nodes.ToHashSet();
            for (int i = collection.Count - 1; i >= 0; i--)
            {
                if (!remainingNodes.Contains(collection[i]))
                {
                    collection.RemoveAt(i);
                }
            }

            var existingNodes = collection.ToHashSet();
            for (int i = 0; i < nodes.Count; i++)
            {
                EntrySelectorTreeNode node = nodes[i];
                if (i < collection.Count && collection[i] == node)
                {
                    continue;
                }
                if (existingNodes.Contains(node))
                {
                    collection.Move(collection.IndexOf(node), i);
                }
                else
                {
                    collection.Insert(i, node);
                }
            }
        }

        private void SynchronizeTreeSelection()
        {
            if (!IsTreeViewActive || SynchronizingTreeSelection)
            {
                return;
            }

            EntrySelectorTreeNode node = SelectedEntryItem is IEntry entry
                ? TreeNodes.GetValueOrDefault(entry)
                : SelectedEntryItem is not null ? TreeOptionNodes.GetValueOrDefault(SelectedEntryItem) : null;
            if (node is not null && (!ActiveTreeNodes.Contains(node) || !node.CanSelect))
            {
                node = null;
            }

            SynchronizingTreeSelection = true;
            try
            {
                if (SelectedTreeNode is { } oldNode && oldNode != node)
                {
                    oldNode.IsSelected = false;
                }
                for (EntrySelectorTreeNode parent = node?.Parent; parent is not null; parent = parent.Parent)
                {
                    parent.IsExpanded = true;
                }
                SelectedTreeNode = node;
                if (node is not null)
                {
                    node.IsSelected = true;
                }
            }
            finally
            {
                SynchronizingTreeSelection = false;
            }
        }

        private void ScrollSelectionIntoView()
        {
            if (IsTreeViewActive)
            {
                SynchronizeTreeSelection();
            }
            else if (SelectedEntryItem is not null)
            {
                EntrySelectorListView.ScrollIntoView(SelectedEntryItem);
            }
        }

        private void FocusEntryView()
        {
            ScrollSelectionIntoView();
            if (IsTreeViewActive)
            {
                EntrySelectorTreeView.Focus();
            }
            else
            {
                EntrySelectorListView.Focus();
            }
        }

        private void UpdateClassFilters(IEnumerable<object> entries)
        {
            List<string> classes = entries.OfType<IEntry>()
                .Select(entry => entry.ClassName)
                .Where(className => !string.IsNullOrEmpty(className))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(className => className, StringComparer.OrdinalIgnoreCase)
                .ToList();
            classes.Insert(0, AllClassesLabel);
            if (AvailableClasses.SequenceEqual(classes))
            {
                return;
            }

            UpdatingClassFilters = true;
            try
            {
                if (!classes.Contains(selectedClass, StringComparer.OrdinalIgnoreCase))
                {
                    selectedClass = AllClassesLabel;
                }
                AvailableClasses.ReplaceAll(classes);
                OnPropertyChanged(nameof(SelectedClass));
                OnPropertyChanged(nameof(ClassFilterVisibility));
            }
            finally
            {
                UpdatingClassFilters = false;
            }
        }

        private void RunItemSearch()
        {
            if (ItemSearch is null)
            {
                return;
            }

            string search = SearchText?.Trim();
            if (string.IsNullOrWhiteSpace(search))
            {
                AllEntriesList.Clear();
                PruneEntrySubtitles();
                UpdateFilteredEntries();
                return;
            }

            Cursor previousCursor = Mouse.OverrideCursor;
            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                List<object> results = ItemSearch(search).ToList();
                AllEntriesList.ReplaceAll(results);
                PruneEntrySubtitles();
                InitializeMeshPreview();
                InitializeAudioPreview();
                UpdateFilteredEntries();
                if (SelectedEntryItem is not null)
                {
                    ScrollSelectionIntoView();
                    EntryFilterTextBox.Focus();
                    EntryFilterTextBox.SelectAll();
                }
            }
            finally
            {
                Mouse.OverrideCursor = previousCursor;
            }
        }

        private bool EntryMatchesSearch(object item, string search)
        {
            if (item is string rootLabel)
            {
                return rootLabel.Contains(search, StringComparison.OrdinalIgnoreCase);
            }

            if (item is not IEntry entry)
            {
                return item?.ToString()?.Contains(search, StringComparison.OrdinalIgnoreCase) == true;
            }

            string normalizedSearch = search.TrimStart('#');
            if (int.TryParse(normalizedSearch, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedUIndex)
                && entry.UIndex == parsedUIndex)
            {
                return true;
            }

            string uIndexText = entry.UIndex.ToString(CultureInfo.InvariantCulture);
            return uIndexText.Contains(normalizedSearch, StringComparison.OrdinalIgnoreCase)
                   || entry.ObjectName.Instanced.Contains(search, StringComparison.OrdinalIgnoreCase)
                   || entry.ClassName.Contains(search, StringComparison.OrdinalIgnoreCase)
                   || entry.InstancedFullPath.Contains(search, StringComparison.OrdinalIgnoreCase)
                   || TryGetWwiseTlkMetadata(entry, out int tlkId, out string subtitle)
                   && WwiseHelper.MatchesWwiseStreamTlkFilter(tlkId, subtitle, normalizedSearch)
                   || GetEntrySubtitle(entry)?.SubText?.Contains(search, StringComparison.OrdinalIgnoreCase) == true;
        }

        private bool TryGetWwiseTlkMetadata(IEntry entry, out int tlkId, out string subtitle)
        {
            tlkId = 0;
            subtitle = null;
            if (entry?.FileRef is not { } package)
            {
                return false;
            }

            int? parsedTlkId = entry.ClassName switch
            {
                "WwiseEvent" => WwiseHelper.GetTlkIdFromWwiseEventName(entry.ObjectName.Name),
                "WwiseStream" => WwiseHelper.GetTlkIdFromWwiseStreamName(entry.ObjectName.Name),
                _ => null
            };
            if (parsedTlkId is not > 0)
            {
                return false;
            }

            tlkId = parsedTlkId.Value;
            var cacheKey = (package, tlkId);
            if (!WwiseTlkSubtitleCache.TryGetValue(cacheKey, out subtitle))
            {
                string resolvedText = TLKManagerWPF.GlobalFindStrRefbyID(tlkId, package);
                subtitle = string.IsNullOrWhiteSpace(resolvedText) || resolvedText == "No Data"
                    ? null
                    : resolvedText.ReplaceLineEndings(" ").Trim();
                WwiseTlkSubtitleCache[cacheKey] = subtitle;
            }

            return true;
        }

        internal TreeViewEntry GetEntrySubtitle(object item)
        {
            if (disposedValue || item is not IEntry entry)
            {
                return null;
            }

            if (!EntrySubtitles.TryGetValue(entry, out TreeViewEntry subtitle))
            {
                subtitle = new TreeViewEntry(entry, alwaysShowSubText: true);
                subtitle.PropertyChanged += EntrySubtitle_PropertyChanged;
                EntrySubtitles.Add(entry, subtitle);
            }
            return subtitle;
        }

        private void EntrySubtitle_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            string search = ItemSearch is null ? SearchText : ItemFilterText;
            if (disposedValue || e.PropertyName != nameof(TreeViewEntry.SubText)
                || string.IsNullOrWhiteSpace(search) || SubtitleFilterRefreshPending)
            {
                return;
            }

            SubtitleFilterRefreshPending = true;
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() =>
            {
                SubtitleFilterRefreshPending = false;
                if (!disposedValue)
                {
                    UpdateFilteredEntries();
                }
            }));
        }

        private void PruneEntrySubtitles()
        {
            HashSet<IEntry> entries = GetEntriesWithAncestors(AllEntriesList.OfType<IEntry>());
            foreach (IEntry entry in TreeNodes.Keys.Where(entry => !entries.Contains(entry)).ToArray())
            {
                TreeNodes[entry].DetachMetadata();
                TreeNodes.Remove(entry);
            }
            var packages = entries.Select(entry => entry.FileRef).ToHashSet();
            foreach (IMEPackage package in TreePackageRoots.Keys.Where(package => !packages.Contains(package)).ToArray())
            {
                TreePackageRoots.Remove(package);
            }
            foreach (object item in TreeOptionNodes.Keys.Where(item => !AllEntriesList.Contains(item)).ToArray())
            {
                TreeOptionNodes.Remove(item);
            }
            foreach (IEntry entry in EntrySubtitles.Keys.Where(entry => !entries.Contains(entry)).ToArray())
            {
                EntrySubtitles[entry].PropertyChanged -= EntrySubtitle_PropertyChanged;
                EntrySubtitles[entry].Dispose();
                EntrySubtitles.Remove(entry);
            }
        }

        /// <summary>
        /// The entry that was selected by the user.
        /// </summary>
        private IEntry ChosenEntry;
        
        /// <summary>
        /// Indicates whether the user selected the "[Package root]" option.
        /// </summary>
        private bool ChoseRoot;

        /// <summary>
        /// The types of entries that can be selected in this dialog instance.
        /// </summary>
        private readonly SupportedTypes SupportedInputTypes;

        /// <summary>
        /// Custom directions text to display to the user, overriding the default.
        /// </summary>
        private string DirectionsTextOverride;
        private string SearchHelpTextOverride;
        
        /// <summary>
        /// Gets the directions text to display to the user based on the supported input types.
        /// </summary>
        public string DirectionsText
        {
            get
            {
                if (DirectionsTextOverride != null) return DirectionsTextOverride;
                switch (SupportedInputTypes)
                {
                    case SupportedTypes.Exports:
                        return "Select an export";
                    case SupportedTypes.Imports:
                        return "Select an import";
                    case SupportedTypes.ExportsAndImports:
                        return "Select an import or export";
                }
                return "Unknown input type selected";
            }
        }

        public string SearchHelpText => SearchHelpTextOverride ?? "Search by export/import number, object name, class, full path, TLK ID, or object subtitle";

        #region IDisposable Support
        /// <summary>
        /// Tracks whether this object has been disposed.
        /// </summary>
        private bool disposedValue = false; // To detect redundant calls

        /// <summary>
        /// Releases resources used by this dialog.
        /// </summary>
        /// <param name="disposing">True if called from Dispose(); false if called from a finalizer</param>
        protected virtual void Dispose(bool disposing)
        {
            if (!disposedValue)
            {
                if (disposing)
                {
                    ItemPreviewSelectionChanged = null;
                    ItemPreview = null;
                    SynchronizingTreeSelection = true;
                    SelectedTreeNode = null;
                    TreeEntries.Clear();
                    ActiveTreeNodes.Clear();
                    foreach (EntrySelectorTreeNode node in TreeNodes.Values)
                    {
                        node.DetachMetadata();
                    }
                    TreeNodes.Clear();
                    TreePackageRoots.Clear();
                    TreeOptionNodes.Clear();
                    foreach (TreeViewEntry subtitle in EntrySubtitles.Values)
                    {
                        subtitle.PropertyChanged -= EntrySubtitle_PropertyChanged;
                        subtitle.Dispose();
                    }
                    EntrySubtitles.Clear();
                    WwiseTlkSubtitleCache.Clear();
                    // TODO: dispose managed state (managed objects).
                    SequencePreviewEditor?.DisposeEmbeddedContent();
                    SequencePreviewEditor = null;
                    TexturePreviewViewer?.Dispose();
                    TexturePreviewViewer = null;
                    Interlocked.Increment(ref TexturePreviewRequestVersion);
                    PackageCache texturePreviewPackageCache = TexturePreviewPackageCache;
                    TexturePreviewPackageCache = null;
                    if (texturePreviewPackageCache is not null)
                    {
                        TexturePreviewResolutionTask.ContinueWith(_ => texturePreviewPackageCache.Dispose(),
                            TaskScheduler.Default);
                    }
                    if (MeshPreviewRenderer is not null)
                    {
                        MeshPreviewRenderer.Loaded -= MeshPreviewRenderer_Loaded;
                        MeshPreviewRenderer.StopRendering();
                        MeshPreviewRenderer.UnloadExport();
                        MeshPreviewRenderer.Dispose();
                        MeshPreviewRenderer = null;
                    }
                    Interlocked.Increment(ref MeshPreviewRequestVersion);
                    PackageCache meshPreviewPackageCache = MeshPreviewPackageCache;
                    MeshPreviewPackageCache = null;
                    if (meshPreviewPackageCache is not null)
                    {
                        MeshPreviewResolutionTask.ContinueWith(_ => meshPreviewPackageCache.Dispose(),
                            TaskScheduler.Default);
                    }
                    AudioPreviewPlayer?.Dispose();
                    AudioPreviewPlayer = null;
                    Interlocked.Increment(ref AudioPreviewRequestVersion);
                    PackageCache audioPreviewPackageCache = AudioPreviewPackageCache;
                    AudioPreviewPackageCache = null;
                    if (audioPreviewPackageCache is not null)
                    {
                        AudioPreviewResolutionTask.ContinueWith(_ => audioPreviewPackageCache.Dispose(),
                            TaskScheduler.Default);
                    }
                    if (PreviewHost is not null)
                    {
                        PreviewHost.Content = null;
                    }
                    Pcc = null;
                }

                // TODO: set large fields to null.

                disposedValue = true;
            }
        }

        /// <summary>
        /// Releases all resources used by this dialog.
        /// </summary>
        public void Dispose()
        {
            // Do not change this code. Put cleanup code in Dispose(bool disposing) above.
            Dispose(true);
        }
        #endregion

        private void OKButton_Click(object sender, RoutedEventArgs e)
        {
        }

        /// <summary>
        /// Handles the Cancel button click event.
        /// </summary>
        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Dispose();
        }

        /// <summary>
        /// Handles key down events in the entry selector combo box, allowing Enter key to accept selection.
        /// </summary>
        private void EntrySearchTextBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Down && FilteredEntriesList.Count > 0)
            {
                if (SelectedEntryItem is null)
                {
                    SelectedEntryItem = FilteredEntriesList[0];
                }

                FocusEntryView();

                e.Handled = true;
                return;
            }

            if (e.Key == Key.Enter && ItemSearch is not null)
            {
                RunItemSearch();
                e.Handled = true;
            }
            else if (IgnorePreviewOnlyAcceptanceKey(e))
            {
                return;
            }
            else if (e.Key == Key.Enter && OKCommand.CanExecute(null))
            {
                OKCommand.Execute(null);
            }
        }

        private void SearchButton_Click(object sender, RoutedEventArgs e)
        {
            RunItemSearch();
        }

        private void EntryFilterTextBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (IgnorePreviewOnlyAcceptanceKey(e)) return;
            if (e.Key == Key.Down && FilteredEntriesList.Count > 0)
            {
                if (SelectedEntryItem is null)
                {
                    SelectedEntryItem = FilteredEntriesList[0];
                }

                FocusEntryView();
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Enter && OKCommand.CanExecute(null))
            {
                OKCommand.Execute(null);
            }
        }

        private void EntrySelectorListView_KeyDown(object sender, KeyEventArgs e)
        {
            if (IgnorePreviewOnlyAcceptanceKey(e)) return;
            if (e.Key == Key.Enter && OKCommand.CanExecute(null))
            {
                OKCommand.Execute(null);
            }
        }

        private void EntrySelectorListView_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (PreviewOnly)
            {
                e.Handled = true;
                return;
            }
            if (e.OriginalSource is DependencyObject source
                && ItemsControl.ContainerFromElement(EntrySelectorListView, source) is ListViewItem
                && OKCommand.CanExecute(null))
            {
                OKCommand.Execute(null);
            }
        }

        private void EntrySelectorTreeView_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            if (SynchronizingTreeSelection || !IsTreeViewActive
                || e.NewValue is not EntrySelectorTreeNode node || !ActiveTreeNodes.Contains(node))
            {
                return;
            }

            SynchronizingTreeSelection = true;
            try
            {
                SelectedTreeNode = node;
                SelectedEntryItem = node.CanSelect && FilteredEntriesList.Contains(node.Item) ? node.Item : null;
            }
            finally
            {
                SynchronizingTreeSelection = false;
            }
        }

        private void EntrySelectorTreeView_KeyDown(object sender, KeyEventArgs e)
        {
            if (IgnorePreviewOnlyAcceptanceKey(e)) return;
            if (e.Key == Key.Enter && OKCommand.CanExecute(null))
            {
                e.Handled = true;
                OKCommand.Execute(null);
            }
        }

        private void EntrySelectorTreeView_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (PreviewOnly)
            {
                e.Handled = true;
                return;
            }
            if (e.OriginalSource is not DependencyObject source
                || ItemsControl.ContainerFromElement(null, source) is not TreeViewItem { DataContext: EntrySelectorTreeNode node } container
                || !node.CanSelect || !FilteredEntriesList.Contains(node.Item))
            {
                return;
            }

            for (DependencyObject current = source; current is not null && current != container;)
            {
                if (current is ToggleButton)
                {
                    return;
                }

                current = current switch
                {
                    Visual or System.Windows.Media.Media3D.Visual3D => VisualTreeHelper.GetParent(current),
                    _ => LogicalTreeHelper.GetParent(current)
                };
            }

            SelectedEntryItem = node.Item;
            if (OKCommand.CanExecute(null))
            {
                e.Handled = true;
                OKCommand.Execute(null);
            }
        }

        private bool IgnorePreviewOnlyAcceptanceKey(KeyEventArgs e)
        {
            if (!PreviewOnly || e.Key != Key.Enter) return false;
            e.Handled = true;
            return true;
        }
    }

    public sealed class EntrySelectorSubtitleConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            return values.Length >= 2 && values[1] is EntrySelector selector
                ? selector.GetEntrySubtitle(values[0])
                : null;
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }
}
