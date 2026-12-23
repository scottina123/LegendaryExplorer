using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LegendaryExplorer.Dialogs;
using LegendaryExplorer.Misc;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.SharedUI.Interfaces;
using LegendaryExplorer.SharedUI.PeregrineTreeView;
using LegendaryExplorer.Tools.PackageEditor;
using LegendaryExplorerCore.Gammtek.IO;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.ObjectInfo;
using MessageBox = LegendaryExplorer.SharedUI.ThemedMessageBox;

namespace LegendaryExplorer.UserControls.ExportLoaderControls
{
    public sealed class SelectedTextureReferenceEventArgs(IEntry textureEntry, bool forceReopen = false) : EventArgs
    {
        public IEntry TextureEntry { get; } = textureEntry;
        public bool ForceReopen { get; } = forceReopen;
    }

    /// <summary>
    /// Interaction logic for BinaryInterpreterWPF.xaml
    /// </summary>
    public partial class BinaryInterpreterWPF : ExportLoaderControl
    {
        public event EventHandler MaterialTextureChanged;
        public event EventHandler<SelectedTextureReferenceEventArgs> SelectedTextureReferenceChanged;
        private bool _suppressTextureSelectionChanged;
        public bool SubstituteImageForHexBox
        {
            get => (bool)GetValue(SubstituteImageForHexBoxProperty);
            set => SetValue(SubstituteImageForHexBoxProperty, value);
        }
        public static readonly DependencyProperty SubstituteImageForHexBoxProperty = DependencyProperty.Register(
            nameof(SubstituteImageForHexBox), typeof(bool), typeof(BinaryInterpreterWPF), new PropertyMetadata(false, SubstituteImageForHexBoxChangedCallback));

        public bool HideHexBox
        {
            get => (bool)GetValue(HideHexBoxProperty);
            set => SetValue(HideHexBoxProperty, value);
        }
        public static readonly DependencyProperty HideHexBoxProperty = DependencyProperty.Register(
            nameof(HideHexBox), typeof(bool), typeof(BinaryInterpreterWPF), new PropertyMetadata(false, HideHexBoxChangedCallback));

        public bool AlwaysLoadRegardlessOfSize
        {
            get => (bool)GetValue(AlwaysLoadRegardlessOfSizeProperty);
            set => SetValue(AlwaysLoadRegardlessOfSizeProperty, value);
        }
        public static readonly DependencyProperty AlwaysLoadRegardlessOfSizeProperty = DependencyProperty.Register(
            nameof(AlwaysLoadRegardlessOfSize), typeof(bool), typeof(BinaryInterpreterWPF), new PropertyMetadata(false));

        /// <summary>
        /// Use only for binding to prevent null bindings
        /// </summary>
        public GenericCommand NavigateToEntryCommandInternal { get; set; }

        public RelayCommand NavigateToEntryCommand
        {
            get => (RelayCommand)GetValue(NavigateToEntryCallbackProperty);
            set => SetValue(NavigateToEntryCallbackProperty, value);
        }

        public static readonly DependencyProperty NavigateToEntryCallbackProperty = DependencyProperty.Register(
            nameof(NavigateToEntryCommand), typeof(RelayCommand), typeof(BinaryInterpreterWPF), new PropertyMetadata(null));

        public RelayCommand OpenEntryInNewWindowCommand
        {
            get => (RelayCommand)GetValue(OpenEntryInNewWindowCommandProperty);
            set => SetValue(OpenEntryInNewWindowCommandProperty, value);
        }

        public static readonly DependencyProperty OpenEntryInNewWindowCommandProperty = DependencyProperty.Register(
            nameof(OpenEntryInNewWindowCommand), typeof(RelayCommand), typeof(BinaryInterpreterWPF), new PropertyMetadata(null));

        public RelayCommand GoToReferenceCommand { get; private set; }

        public int HexBoxMinWidth
        {
            get => (int)GetValue(HexBoxMinWidthProperty);
            set => SetValue(HexBoxMinWidthProperty, value);
        }
        public static readonly DependencyProperty HexBoxMinWidthProperty = DependencyProperty.Register(
            nameof(HexBoxMinWidth), typeof(int), typeof(BinaryInterpreterWPF), new PropertyMetadata(default(int)));

        public int HexBoxMaxWidth
        {
            get => (int)GetValue(HexBoxMaxWidthProperty);
            set => SetValue(HexBoxMaxWidthProperty, value);
        }
        public static readonly DependencyProperty HexBoxMaxWidthProperty = DependencyProperty.Register(
            nameof(HexBoxMaxWidth), typeof(int), typeof(BinaryInterpreterWPF), new PropertyMetadata(default(int)));


        /// <summary>
        /// The UI host that is hosting this instance of Binary Interpreter. This can be set as busy when doing things like resolving imports
        /// </summary>
        public IBusyUIHost HostingControl
        {
            get => (IBusyUIHost)GetValue(HostingControlProperty);
            set => SetValue(HostingControlProperty, value);
        }

        public static readonly DependencyProperty HostingControlProperty = DependencyProperty.Register(
            nameof(HostingControl), typeof(IBusyUIHost), typeof(BinaryInterpreterWPF));

        private string _selectedFileOffset;
        public string SelectedFileOffset
        {
            get => _selectedFileOffset;
            set => SetProperty(ref _selectedFileOffset, value);
        }

        private int? _byteShiftUpDownValue;
        public int? ByteShiftUpDownValue
        {
            get => _byteShiftUpDownValue;
            set => SetProperty(ref _byteShiftUpDownValue, value);
        }

        private int? _addArrayCount = 1;
        public int? AddArrayCount
        {
            get => _addArrayCount;
            set => SetProperty(ref _addArrayCount, value);
        }

        private Visibility _genericEditorSetVisibility;
        public Visibility GenericEditorSetVisibility
        {
            get => _genericEditorSetVisibility;
            set => SetProperty(ref _genericEditorSetVisibility, value);
        }
        private readonly List<FrameworkElement> EditorSetElements = new();
        public ObservableCollectionExtended<BinInterpNode> TreeViewItems { get; } = new();
        public ObservableCollectionExtended<IndexedName> ParentNameList { get; private set; }
        private IReadOnlyList<IndexedName> InlineNameChoices;
        public enum InterpreterMode
        {
            Objects,
            Names,
            Integers,
            Floats
        }

        private InterpreterMode interpreterMode = InterpreterMode.Objects;
        private bool LoadingNewData;

        public BinaryInterpreterWPF() : base("Binary Interpreter")
        {
            ByteShiftUpDownValue = 0;
            InitializeComponent();
            LoadCommands();
            EditorSetElements.Add(Value_TextBox); //str, strref, int, float, obj
            EditorSetElements.Add(Value_ComboBox); //bool, name
            EditorSetElements.Add(NameIndexPrefix_TextBlock); //nameindex
            EditorSetElements.Add(NameIndex_TextBox); //nameindex
            EditorSetElements.Add(ParsedValue_TextBlock);
            EditorSetElements.Add(AddArrayCount_UpDown);
            EditorSetElements.Add(AddArrayElement_Button);
            EditorSetElements.Add(RemoveArrayElement_Button);
            EditorSetElements.Add(EditorSet_Separator_LeftsideArray);

            //EditorSetElements.Add(EditorSet_ArraySetSeparator);
            Set_Button.Visibility = Visibility.Collapsed;
            EditorSet_Separator.Visibility = Visibility.Collapsed;
            GenericEditorSetVisibility = Visibility.Collapsed;
            GenericParsing_ComboBox.ItemsSource = Enum.GetValues(typeof(InterpreterMode)).Cast<InterpreterMode>();
            GenericParsing_ComboBox.SelectedItem = InterpreterMode.Objects;
        }

        #region Commands
        public ICommand CopyOffsetCommand { get; set; }
        public ICommand OpenInPackageEditorCommand { get; set; }
        public ICommand FindDefinitionOfImportCommand { get; set; }
        public ICommand CopyGuidCommand { get; set; }
        
        public ICommand GoToReferencedOffsetCommand { get; set; }

        private void LoadCommands()
        {
            CopyOffsetCommand = new RelayCommand(CopyFileOffsetToClipboard, OffsetIsSelected);
            NavigateToEntryCommandInternal = new GenericCommand(FireNavigateCallback, CanFireNavigateCallback);
            GoToReferenceCommand = new RelayCommand(NavigateToReference, CanNavigateToReference);
            OpenInPackageEditorCommand = new GenericCommand(OpenInPackageEditor, IsSelectedItemAnObjectRef);
            FindDefinitionOfImportCommand = new GenericCommand(FindDefinitionOfImport, IsSelectedItemAnImportObjectRef);
            CopyGuidCommand = new GenericCommand(CopyGuid, IsSelectedItemAGuid);
            GoToReferencedOffsetCommand = new GenericCommand(GoToReferencedOffset, IsSelectedItemAnOffsetRef);
        }

        private void CopyGuid()
        {
            if (BinaryInterpreter_TreeView.SelectedItem is BinInterpNode b)
            {
                // How to use DataReadOnly here?
                var stream = new EndianReader(new MemoryStream(CurrentLoadedExport.Data));
                stream.Seek(b.GetPos(), SeekOrigin.Begin);
                var g = stream.ReadGuid();
                Clipboard.SetText(g.ToString().Replace(" ", ""));
            }
        }

        private bool IsSelectedItemAnObjectRef()
        {
            return BinaryInterpreter_TreeView.SelectedItem is BinInterpNode b && IsObjectNodeType(b);
        }
        private bool IsSelectedItemAnImportObjectRef()
        {
            return BinaryInterpreter_TreeView.SelectedItem is BinInterpNode b && IsImportObjectNodeType(b);
        }

        private bool IsSelectedItemAGuid()
        {
            return BinaryInterpreter_TreeView.SelectedItem is BinInterpNode { Tag: NodeType.Guid };
        }
        
        private void GoToReferencedOffset()
        {
            if (BinaryInterpreter_TreeView.SelectedItem is BinInterpNodeOffsetReference { Tag: NodeType.ReferenceToOffset, OffsetTarget: >=0 } b)
            {
                AttemptSelectEntryWithOffset(TreeViewItems, b.OffsetTarget);
            }
        }

        private bool IsSelectedItemAnOffsetRef()
        {
            return BinaryInterpreter_TreeView.SelectedItem is BinInterpNode { Tag: NodeType.ReferenceToOffset };
        }

        private void FireNavigateCallback()
        {
            NavigateToReference(BinaryInterpreter_TreeView.SelectedItem, false);
        }

        private bool CanFireNavigateCallback()
        {
            return GetReferenceEntry(BinaryInterpreter_TreeView.SelectedItem) is { } entry && NavigateToEntryCommand?.CanExecute(entry) == true;
        }

        private IEntry GetReferenceEntry(object parameter)
        {
            if (CurrentLoadedExport is not { } export)
            {
                return null;
            }
            if (parameter is UPropertyTreeViewEntry { Property: ObjectProperty property } propertyNode)
            {
                return propertyNode.AttachedExport == export ? export.FileRef.GetEntry(property.Value) : null;
            }
            if (parameter is not BinInterpNode { IsObjectReference: true } node)
            {
                return null;
            }
            if (node.MaterialTexture is { } texture)
            {
                return texture.Material.FileRef.GetEntry(texture.ReadIndex());
            }
            if (node.ReferencedEntryUIndex is int referencedIndex)
            {
                return export.FileRef.GetEntry(referencedIndex);
            }
            if (!IsObjectNodeType(node) && node.IsWwiseStreamReference)
            {
                return export.FileRef.GetEntry(node.ReferencedWwiseStreamUIndex) is ExportEntry { ClassName: "WwiseStream" } stream
                    ? stream : null;
            }
            var data = export.DataReadOnly;
            if (node.Offset < 0 || node.Offset > data.Length - sizeof(int))
            {
                return null;
            }
            int index = EndianReader.ToInt32(data, node.Offset, export.FileRef.Endian);
            return export.FileRef.GetEntry(index);
        }

        private bool CanNavigateToReference(object parameter)
        {
            var command = InterpreterEntryNavigation.GetCommand(NavigateToEntryCommand, OpenEntryInNewWindowCommand,
                Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
            return GetReferenceEntry(parameter) is { } entry && command?.CanExecute(entry) == true;
        }

        private void NavigateToReference(object parameter)
        {
            NavigateToReference(parameter, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        }

        private void NavigateToReference(object parameter, bool openInNewWindow)
        {
            var command = InterpreterEntryNavigation.GetCommand(NavigateToEntryCommand, OpenEntryInNewWindowCommand, openInNewWindow);
            if (GetReferenceEntry(parameter) is { } entry && command?.CanExecute(entry) == true)
            {
                command.Execute(entry);
            }
        }

        private void OpenInPackageEditor()
        {
            if (BinaryInterpreter_TreeView.SelectedItem is BinInterpNode b && IsObjectNodeType(b))
            {
                int index = b.UIndexValue == 0 ? b.GetObjectRefValue(CurrentLoadedExport) : b.UIndexValue;
                if (CurrentLoadedExport.FileRef.IsEntry(index))
                {
                    var p = new PackageEditorWindow();
                    p.Show();
                    p.LoadFile(CurrentLoadedExport.FileRef.FilePath, index);
                    p.Activate(); //bring to front  
                }
            }
        }

        private void FindDefinitionOfImport()
        {
            if (BinaryInterpreter_TreeView.SelectedItem is BinInterpNode b && IsImportObjectNodeType(b))
            {
                if (CurrentLoadedExport.FileRef.IsEntry(b.UIndexValue))
                {
                    int index = b.UIndexValue == 0 ? b.GetObjectRefValue(CurrentLoadedExport) : b.UIndexValue;
                    var import = CurrentLoadedExport.FileRef.GetImport(index);
                    if (HostingControl is not null)
                    {
                        HostingControl.IsBusy = true;
                        HostingControl.BusyText = "Attempting to find source of import...";
                    }
                    Task.Run(() => EntryImporter.ResolveImport(import, new PackageCache())).ContinueWithOnUIThread(prevTask =>
                    {
                        if (HostingControl is not null) HostingControl.IsBusy = false;
                        if (prevTask.Result is ExportEntry res)
                        {
                            var pwpf = new PackageEditorWindow();
                            pwpf.Show();
                            pwpf.LoadEntry(res);
                            pwpf.RestoreAndBringToFront();
                        }
                        else
                        {
                            MessageBox.Show(
                                "Could not find the export that this import references.\nHas the link or name (including parents) of this import been changed?\nDo the filenames match the BioWare naming scheme if it's a BioX file?");
                        }
                    });
                }
            }
        }

        private bool IsImportObjectNodeType(object nodeobj)
        {
            if (nodeobj is BinInterpNode b && IsObjectNodeType(nodeobj))
            {
                int index = b.UIndexValue == 0 ? b.GetObjectRefValue(CurrentLoadedExport) : b.UIndexValue;
                return CurrentLoadedExport.FileRef.IsImport(index);
            }
            return false;
        }

        private static bool IsObjectNodeType(object nodeobj)
        {
            if (nodeobj is BinInterpNode { Tag: var type })
            {
                if (type == NodeType.ArrayLeafObject) return true;
                if (type == NodeType.ObjectProperty) return true;
                if (type == NodeType.StructLeafObject) return true;
            }

            return false;
        }

        private void CopyFileOffsetToClipboard(object obj)
        {
            Clipboard.SetText(SelectedFileOffset);
        }

        private bool OffsetIsSelected(object obj)
        {
            return BinaryInterpreter_Hexbox.SelectionStart >= 0;
        }
        #endregion

        public static readonly HashSet<string> ParsableBinaryClasses =
        [
            "AnimSequence",
            "ArrayProperty",
            "BioCodexMap",
            "BioConsequenceMap",
            "BioCreatureSoundSet",
            "BioDynamicAnimSet",
            "BioGestureRuntimeData",
            "BioMaterialInstanceConstant",
            "BioMorphFace",
            "BioOutcomeMap",
            "BioPawn",
            "BioQuestMap",
            "BioSocketSupermodel",
            "BioSoundNodeWaveStreamingData",
            "BioStage",
            "BioStateEventMap",
            "BioTlkFileSet",
            "BioMask4Property",
            "BoolProperty",
            "BrushComponent",
            "ByteProperty",
            "Class",
            "ClassProperty",
            "ComponentProperty",
            "Const",
            "CookedBulkDataInfoContainer",
            "CoverMeshComponent",
            "BioDecalComponent",
            "DecalComponent",
            "DecalMaterial",
            "DelegateProperty",
            "DirectionalLightComponent",
            "DominantDirectionalLightComponent",
            "DominantPointLightComponent",
            "DominantSpotLightComponent",
            "Enum",
            "FaceFXAnimSet",
            "FaceFXAsset",
            "FloatProperty",
            "FluidSurfaceComponent",
            "ForceFeedbackWaveform",
            "FracturedStaticMesh",
            "FracturedStaticMeshComponent",
            "Function",
            "GuidCache",
            "InteractiveFoliageComponent",
            "InterfaceProperty",
            "IntProperty",
            "Level",
            "LightMapTexture2D",
            "MapProperty",
            "Material",
            "MaterialInstanceConstant",
            "MaterialInstanceConstants",
            "MaterialInstanceTimeVarying",
            "MetaData",
            "Model",
            "ModelComponent",
            "MorphTarget",
            "NameProperty",
            "ObjectProperty",
            "ObjectRedirector",
            "PhysicsAssetInstance",
            "PointLightComponent",
            "Polys",
            "PrefabInstance",
            "RB_BodySetup",
            "SFXNav_LargeMantleNode",
            "SFXMorphFaceFrontEndDataSource",
            "ScriptStruct",
            "ShaderCache",
            "ShaderCachePayload",
            "ShadowMap1D",
            "ShadowMapTexture2D",
            "SkeletalMesh",
            "SkyLightComponent",
            "SoundCue",
            "SoundNodeWave",
            "SphericalHarmonicLightComponent",
            "SplineMeshComponent",
            "SpotLightComponent",
            "State",
            "StaticLightCollectionActor",
            "StaticMesh",
            "StaticMeshCollectionActor",
            "StaticMeshComponent",
            "StrProperty",
            "StringRefProperty",
            "StructProperty",
            "Terrain",
            "TerrainComponent",
            "TerrainWeightMapTexture",
            "TextBuffer",
            "Texture2D",
            "TextureFlipBook",
            "TextureMovie",
            "World",
            "WwiseBank",
            "WwiseEvent",
            "WwiseStream",
            "Bio2DANumberedRows",
            "Bio2DA"
        ];

        public override bool CanParse(ExportEntry exportEntry)
        {
            //return exportEntry.HasStack || ((ParsableBinaryClasses.Contains(exportEntry.ClassName) || exportEntry.IsA("BioPawn")) && !exportEntry.IsDefaultObject)
            //    || exportEntry.TemplateOwnerClassIdx >= 0;

            // crossgen 9/24/2021
            // 05/14/2024 - More research into what first few bytes before properties are
            return exportEntry.HasStack || exportEntry.TemplateOwnerClassIdx >= 0 || exportEntry.GetPropertyStart() >= 4 || exportEntry.propsEnd() < exportEntry.DataSize;
        }

        public override void PopOut()
        {
            if (CurrentLoadedExport != null)
            {
                ExportLoaderHostedWindow elhw = new ExportLoaderHostedWindow(new BinaryInterpreterWPF() { AlwaysLoadRegardlessOfSize = true }, CurrentLoadedExport)
                {
                    Title = $"{CurrentLoadedExport.UIndex} {CurrentLoadedExport.InstancedFullPath} - {CurrentLoadedExport.FileRef.FilePath}"
                };
                elhw.Show();
            }
        }

        private int PreviousLoadedUIndex = -1;
        private string PreviousSelectedTreePath;
        private readonly HashSet<string> PreviousExpandedTreePaths = [];
        private string PendingInlineEditorPath;
        private string PendingInlineEditorName;
        private int PendingInlineEditorCaretIndex = -1;
        private ReferenceIssue pendingReferenceIssue;
        private int referenceSelectionVersion;
        private int binaryScanVersion;
        private bool isBinaryScanRunning;

        public override void LoadExport(ExportEntry exportEntry)
        {
            binaryScanVersion++;
            isBinaryScanRunning = false;
            pendingReferenceIssue = null;
            if (CurrentLoadedExport?.FileRef != exportEntry.FileRef)
            {
                InlineNameChoices = null;
            }
            bool isReloadingCurrentExport = CurrentLoadedExport?.FileRef == exportEntry.FileRef && CurrentLoadedExport.UIndex == exportEntry.UIndex;
            if (!isReloadingCurrentExport)
            {
                PreviousSelectedTreePath = null;
            }
            PreviousExpandedTreePaths.Clear();
            LoadingNewData = true;
            ByteShift_UpDown.Value = 0;
            if (CurrentLoadedExport != null)
            {
                PreviousLoadedUIndex = CurrentLoadedExport.UIndex;
                if (isReloadingCurrentExport)
                {
                    CaptureTreeState();
                }
            }

            CurrentLoadedExport = exportEntry;
            WwiseStreamFilterText = null;
            WwiseStreamFilterVisibility = exportEntry.ClassName is "WwiseBank" or "WwiseEvent"
                ? Visibility.Visible
                : Visibility.Collapsed;

            OnDemand_Panel.Visibility = Visibility.Visible;
            LoadedContent_Panel.Visibility = Visibility.Collapsed;
            if (CurrentLoadedExport.DataSize < 20480 || Settings.BinaryInterpreter_SkipAutoParseSizeCheck || AlwaysLoadRegardlessOfSize)
            {
                StartBinaryScan();
            }
            else
            {
                ParseBinary_Button.Visibility = Visibility.Visible;
                ParseBinary_Spinner.Visibility = Visibility.Collapsed;
                OnDemand_Title_TextBlock.Text = "This export is larger than 20KB";
                OnDemand_Subtext_TextBlock.Text = "Large exports are not automatically parsed to improve performance";
            }
            LoadingNewData = false; //technically not true, since it's background thread. However, for the purposes of resetting controls, it is done loading.
        }

        private string GetTreePath(BinInterpNode target)
        {
            for (int i = 0; i < TreeViewItems.Count; i++)
            {
                if (TryGetTreePath(TreeViewItems[i], target, i.ToString(), out string path))
                {
                    return path;
                }
            }
            return null;
        }

        private static bool TryGetTreePath(BinInterpNode node, BinInterpNode target, string path, out string result)
        {
            if (ReferenceEquals(node, target))
            {
                result = path;
                return true;
            }

            for (int i = 0; i < node.Items.Count; i++)
            {
                if (node.Items[i] is BinInterpNode child && TryGetTreePath(child, target, $"{path}/{i}", out result))
                {
                    return true;
                }
            }

            result = null;
            return false;
        }

        #region static stuff

        #endregion

        private void StartBinaryScan()
        {
            if (CurrentLoadedExport is null)
            {
                return;
            }
            int scanVersion = ++binaryScanVersion;
            var scannedExport = CurrentLoadedExport;
            isBinaryScanRunning = true;
            OnDemand_Title_TextBlock.Text = "Parsing binary";
            OnDemand_Subtext_TextBlock.Text = "Please wait";
            ParseBinary_Button.Visibility = Visibility.Collapsed;
            ParseBinary_Spinner.Visibility = Visibility.Visible;
            BinaryInterpreter_Hexbox.ByteProvider = CurrentLoadedExport.GetByteProvider();
            hb1_SelectionChanged(BinaryInterpreter_Hexbox, EventArgs.Empty);//reassigning the ByteProvider won't trigger this, leaving old info in statusbar
            int binarystart = 0;
            if (CurrentLoadedExport.ClassName != "Class")
            {
                binarystart = CurrentLoadedExport.propsEnd();
            }

            //top node will always be of this element type.
            var topLevelTree = new BinInterpNode
            {
                Header = $"{binarystart:X4} : {CurrentLoadedExport.InstancedFullPath} - Binary start",
                Tag = NodeType.Root,
                Offset = binarystart,
                IsExpanded = true
            };
            //BinaryInterpreter_TreeView.Items.Add(topLevelTree);

            Task.Run(() => PerformScanBackground(topLevelTree, binarystart))
                .ContinueWithOnUIThread(prevTask =>
                {
                    if (scanVersion != binaryScanVersion || !ReferenceEquals(CurrentLoadedExport, scannedExport))
                    {
                        return;
                    }
                    isBinaryScanRunning = false;
                    var result = prevTask.Result;
                    OnDemand_Panel.Visibility = Visibility.Collapsed;
                    LoadedContent_Panel.Visibility = Visibility.Visible;
                    InitializeInlineEditors(result);
                    bool isReloadingSameExport = PreviousLoadedUIndex == CurrentLoadedExport?.UIndex;
                    _suppressTextureSelectionChanged = isReloadingSameExport;
                    try
                    {
                        TreeViewItems.Replace(result);
                        ApplyWwiseStreamFilter();
                    }
                    finally
                    {
                        _suppressTextureSelectionChanged = false;
                    }

                    if (pendingReferenceIssue is not null)
                    {
                        SelectPendingReferenceIssue();
                    }
                    else if (isReloadingSameExport)
                    {
                        BinInterpNode restoredNode = RestoreTreeState(result);
                        NotifySelectedTextureReferenceChanged(restoredNode);
                    }
                    else
                    {
                        NotifySelectedTextureReferenceChanged(BinaryInterpreter_TreeView.SelectedItem as BinInterpNode);
                    }
                });
        }

        private void CaptureTreeState()
        {
            var selectedNode = BinaryInterpreter_TreeView.SelectedItem as BinInterpNode;
            for (int i = 0; i < TreeViewItems.Count; i++)
            {
                CaptureTreeState(TreeViewItems[i], i.ToString(), selectedNode);
            }
        }

        private void CaptureTreeState(BinInterpNode node, string path, BinInterpNode selectedNode)
        {
            if (node.IsExpanded)
            {
                PreviousExpandedTreePaths.Add(path);
            }
            if (ReferenceEquals(node, selectedNode))
            {
                PreviousSelectedTreePath = path;
            }

            for (int i = 0; i < node.Items.Count; i++)
            {
                if (node.Items[i] is BinInterpNode child)
                {
                    CaptureTreeState(child, $"{path}/{i}", selectedNode);
                }
            }
        }

        private BinInterpNode RestoreTreeState(BinInterpNode root)
        {
            var selectedNode = RestoreTreeState(root, "0");
            if (selectedNode is not null)
            {
                Dispatcher.BeginInvoke(() =>
                {
                    selectedNode.IsProgramaticallySelecting = false;
                    selectedNode.IsSelected = true;
                }, DispatcherPriority.ContextIdle);
            }
            return selectedNode;
        }

        private BinInterpNode RestoreTreeState(BinInterpNode node, string path)
        {
            node.IsExpanded = PreviousExpandedTreePaths.Contains(path);
            BinInterpNode selectedNode = path == PreviousSelectedTreePath ? node : null;

            for (int i = 0; i < node.Items.Count; i++)
            {
                if (node.Items[i] is BinInterpNode child)
                {
                    var selectedChild = RestoreTreeState(child, $"{path}/{i}");
                    selectedNode ??= selectedChild;
                }
            }

            return selectedNode;
        }

        internal static IEntry ResolveSelectedTextureEntry(BinInterpNode node, ExportEntry currentExport)
        {
            if (node is not { IsTextureReference: true } || currentExport?.FileRef is not { } package)
            {
                return null;
            }

            int index;
            try
            {
                index = node.GetObjectRefValue(currentExport);
            }
            catch
            {
                return null;
            }

            if (index == 0)
            {
                return null;
            }

            IEntry entry = package.GetEntry(index);
            return InterpreterExportLoader.IsPreviewableTextureEntry(entry) ? entry : null;
        }

        private void NotifySelectedTextureReferenceChanged(BinInterpNode node, bool forceReopen = false)
        {
            if (_suppressTextureSelectionChanged)
            {
                return;
            }

            SelectedTextureReferenceChanged?.Invoke(
                this,
                new SelectedTextureReferenceEventArgs(ResolveSelectedTextureEntry(node, CurrentLoadedExport), forceReopen));
        }

        private void BinaryNode_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: BinInterpNode node } || IsClickInsideButton(e.OriginalSource))
            {
                return;
            }

            if (!node.IsSelected)
            {
                node.IsProgramaticallySelecting = false;
                node.IsSelected = true;
            }
            else if (e.ClickCount == 1 && ReferenceEquals(BinaryInterpreter_TreeView.SelectedItem, node))
            {
                NotifySelectedTextureReferenceChanged(node, forceReopen: true);
            }
        }

        private static bool IsClickInsideButton(object originalSource)
        {
            for (DependencyObject current = originalSource as DependencyObject; current != null;)
            {
                if (current is ButtonBase)
                {
                    return true;
                }
                current = VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current);
            }
            return false;
        }

        private void BinaryNode_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount != 2 || sender is not FrameworkElement { DataContext: BinInterpNode node } || !node.IsInlineEditable || CurrentLoadedExport is null)
            {
                return;
            }

            node.IsSelected = true;
            BeginInlineEdit(node);
            e.Handled = true;
        }

        private void InitializeInlineEditors(BinInterpNode node)
        {
            if (node.IsInlineEditable)
            {
                BeginInlineEdit(node);
            }

            foreach (BinInterpNode child in node.Items.OfType<BinInterpNode>())
            {
                child.Parent = node;
                InitializeInlineEditors(child);
            }
        }

        private void BeginInlineEdit(BinInterpNode node)
        {
            int offset = node.GetPos();
            var data = CurrentLoadedExport.DataReadOnly;
            switch (node.Tag)
            {
                case NodeType.ArrayLeafInt:
                case NodeType.StructLeafInt:
                    node.InlineEditorValue = EndianReader.ToInt32(data, offset, CurrentLoadedExport.FileRef.Endian).ToString();
                    break;
                case NodeType.ArrayLeafFloat:
                case NodeType.StructLeafFloat:
                    node.InlineEditorValue = EndianReader.ToSingle(data, offset, CurrentLoadedExport.FileRef.Endian).ToString();
                    break;
                case NodeType.ArrayLeafBool:
                    node.InlineEditorValue = (data[offset] != 0).ToString();
                    break;
                case NodeType.StructLeafBool:
                    node.InlineEditorValue = (EndianReader.ToInt32(data, offset, CurrentLoadedExport.FileRef.Endian) != 0).ToString();
                    break;
                case NodeType.ArrayLeafByte:
                case NodeType.StructLeafByte:
                    node.InlineEditorValue = data[offset].ToString();
                    break;
                case NodeType.Guid:
                    node.InlineEditorValue = EndianReader.ToGuid(data.Slice(offset, 16), CurrentLoadedExport.FileRef.Endian).ToString();
                    break;
                case NodeType.ArrayLeafObject:
                case NodeType.StructLeafObject:
                    int objectIndex = node.MaterialTexture?.ReadIndex()
                        ?? EndianReader.ToInt32(data, offset, CurrentLoadedExport.FileRef.Endian);
                    node.InlineObjectIndexValue = objectIndex.ToString();
                    node.InlineObjectDisplayValue = GetInlineObjectDisplayText(objectIndex);
                    break;
                case NodeType.ArrayLeafName:
                case NodeType.ArrayLeafEnum:
                case NodeType.StructLeafName:
                case NodeType.StructLeafEnum:
                    int nameIndex = EndianReader.ToInt32(data, offset, CurrentLoadedExport.FileRef.Endian);
                    int nameNumber = EndianReader.ToInt32(data, offset + 4, CurrentLoadedExport.FileRef.Endian);
                    node.InlineNameChoices = ParentNameList is not null
                        ? ParentNameList
                        : InlineNameChoices ??= CurrentLoadedExport.FileRef.Names.Select((name, index) => new IndexedName(index, name)).ToList();
                    node.InlineNameValue = CurrentLoadedExport.FileRef.GetNameEntry(nameIndex);
                    node.InlineNameIndexValue = nameNumber.ToString();
                    break;
            }

            node.IsInlineEditing = true;
        }

        private string GetInlineObjectDisplayText(int objectIndex)
        {
            return objectIndex == 0 ? "None" : CurrentLoadedExport.FileRef.GetEntryString(objectIndex);
        }

        private void InlineObjectIndex_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: BinInterpNode node } && int.TryParse(node.InlineObjectIndexValue, out int objectIndex))
            {
                node.InlineObjectDisplayValue = GetInlineObjectDisplayText(objectIndex);
            }
        }

        private void InlineObjectDisplay_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: BinInterpNode node }
                || CurrentLoadedExport is null
                || node.MaterialTexture != null && e.ClickCount != 2
                || (!node.IsMaterialReference && !node.IsTextureReference))
            {
                return;
            }

            e.Handled = true;
            node.IsProgramaticallySelecting = false;
            node.IsSelected = true;

            int.TryParse(node.InlineObjectIndexValue, out int currentIndex);
            int selectedIndex;
            if (node.IsTextureReference)
            {
                var (selectedNull, selectedEntry) = EntrySelector.GetEntryWithNoOption<IEntry>(
                    Window.GetWindow(this),
                    CurrentLoadedExport.FileRef,
                    "Select a texture to apply.",
                    predicate: entry => entry.IsA("Texture"),
                    defaultItem: currentIndex == 0 ? "0 Null" : CurrentLoadedExport.FileRef.GetEntry(currentIndex),
                    noOptionLabel: "0 Null",
                    texturePreview: true);
                if (!selectedNull && selectedEntry == null)
                    return;
                selectedIndex = selectedNull ? 0 : selectedEntry.UIndex;
            }
            else
            {
                var selectedEntry = EntrySelector.GetEntry<IEntry>(
                    Window.GetWindow(this),
                    CurrentLoadedExport.FileRef,
                    "Select a Material or MaterialInstanceConstant to apply.",
                    entry => entry.ClassName is "Material" or "MaterialInstanceConstant",
                    CurrentLoadedExport.FileRef.GetEntry(currentIndex));
                if (selectedEntry == null)
                    return;
                selectedIndex = selectedEntry.UIndex;
            }

            node.InlineObjectIndexValue = selectedIndex.ToString();
            node.InlineObjectDisplayValue = GetInlineObjectDisplayText(selectedIndex);
            TryCommitInlineEditor(node);
        }

        private void InlineObjectIndex_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2 && sender is FrameworkElement { DataContext: BinInterpNode { IsTextureReference: true } })
                InlineObjectDisplay_PreviewMouseLeftButtonDown(sender, e);
        }

        private void InlineEditor_KeyDown(object sender, KeyEventArgs e)
        {
            if (sender is not FrameworkElement element)
            {
                return;
            }

            BinInterpNode node = element.Tag as BinInterpNode ?? element.DataContext as BinInterpNode;
            if (node is null)
            {
                return;
            }

            switch (e.Key)
            {
                case Key.Enter:
                    if (TryCommitInlineEditor(node, element))
                    {
                        e.Handled = true;
                    }
                    break;
                case Key.Escape:
                    BeginInlineEdit(node);
                    e.Handled = true;
                    break;
            }
        }

        private void InlineEditorConfirmButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: BinInterpNode node })
            {
                TryCommitInlineEditor(node);
            }
        }

        private bool TryCommitInlineEditor(BinInterpNode node, FrameworkElement sourceEditor = null)
        {
            if (node is null || CurrentLoadedExport is null)
            {
                return false;
            }

            PrepareInlineEditorRestore(node, sourceEditor);
            bool committed = TryWriteNodeValue(node, node.InlineEditorValue, node.InlineObjectIndexValue, node.InlineNameValue, node.InlineNameIndexValue);
            if (!committed)
            {
                ClearPendingInlineEditorRestore();
            }
            return committed;
        }

        private void PrepareInlineEditorRestore(BinInterpNode node, FrameworkElement sourceEditor)
        {
            PendingInlineEditorPath = GetTreePath(node);
            PendingInlineEditorName = sourceEditor?.Name ?? node.Tag switch
            {
                NodeType.ArrayLeafObject or NodeType.StructLeafObject => "InlineObjectIndexEditor",
                NodeType.ArrayLeafName or NodeType.ArrayLeafEnum or NodeType.StructLeafName or NodeType.StructLeafEnum => "InlineNameEditor",
                _ => "InlineScalarEditor"
            };
            PendingInlineEditorCaretIndex = sourceEditor is TextBox textBox ? textBox.CaretIndex : -1;
            PreviousSelectedTreePath = PendingInlineEditorPath ?? PreviousSelectedTreePath;
            node.IsProgramaticallySelecting = false;
            node.IsSelected = true;
        }

        private void InlineEditor_Loaded(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: BinInterpNode node } editor || editor.Name != PendingInlineEditorName || GetTreePath(node) != PendingInlineEditorPath)
            {
                return;
            }

            Dispatcher.BeginInvoke(() =>
            {
                editor.Focus();
                Keyboard.Focus(editor);
                if (editor is TextBox textBox)
                {
                    textBox.CaretIndex = PendingInlineEditorCaretIndex >= 0
                        ? Math.Min(PendingInlineEditorCaretIndex, textBox.Text?.Length ?? 0)
                        : textBox.Text?.Length ?? 0;
                }
                ClearPendingInlineEditorRestore();
            }, DispatcherPriority.ApplicationIdle);
        }

        private void ClearPendingInlineEditorRestore()
        {
            PendingInlineEditorPath = null;
            PendingInlineEditorName = null;
            PendingInlineEditorCaretIndex = -1;
        }

        private bool TryWriteNodeValue(BinInterpNode node, string scalarValue, string objectIndexValue, string nameValue, string nameNumberValue)
        {
            if (node.MaterialTexture is { } textureReference)
            {
                if (!int.TryParse(objectIndexValue ?? scalarValue, out int textureIndex)
                    || textureIndex != 0 && Pcc.GetEntry(textureIndex)?.IsA("Texture") != true)
                    return ShowInvalidInlineValue("Enter 0 or a texture entry index from this package.");

                if (textureReference.ReadIndex() != textureIndex)
                {
                    textureReference.WriteIndex(textureIndex);
                    node.UIndexValue = textureIndex;
                    LoadExport(CurrentLoadedExport);
                    MaterialTextureChanged?.Invoke(this, EventArgs.Empty);
                }
                return true;
            }

            int offset = node.GetPos();
            byte[] data = CurrentLoadedExport.Data;
            var endian = CurrentLoadedExport.FileRef.Endian;

            switch (node.Tag)
            {
                case NodeType.ArrayLeafInt:
                case NodeType.StructLeafInt:
                    if (!int.TryParse(scalarValue, out int intValue))
                    {
                        return ShowInvalidInlineValue("Enter a valid 32-bit integer.");
                    }
                    data.OverwriteRange(offset, EndianBitConverter.GetBytes(intValue, endian));
                    break;
                case NodeType.ArrayLeafFloat:
                case NodeType.StructLeafFloat:
                    if (!float.TryParse(scalarValue, out float floatValue))
                    {
                        return ShowInvalidInlineValue("Enter a valid floating-point value.");
                    }
                    data.OverwriteRange(offset, EndianBitConverter.GetBytes(BitConverter.SingleToInt32Bits(floatValue), endian));
                    break;
                case NodeType.ArrayLeafBool:
                    if (!bool.TryParse(scalarValue, out bool arrayBoolValue))
                    {
                        return ShowInvalidInlineValue("Enter True or False.");
                    }
                    data[offset] = arrayBoolValue ? (byte)1 : (byte)0;
                    break;
                case NodeType.StructLeafBool:
                    if (!bool.TryParse(scalarValue, out bool boolValue))
                    {
                        return ShowInvalidInlineValue("Enter True or False.");
                    }
                    data.OverwriteRange(offset, EndianBitConverter.GetBytes(boolValue ? 1 : 0, endian));
                    break;
                case NodeType.ArrayLeafByte:
                case NodeType.StructLeafByte:
                    if (!byte.TryParse(scalarValue, out byte byteValue))
                    {
                        return ShowInvalidInlineValue("Enter an integer from 0 through 255.");
                    }
                    data[offset] = byteValue;
                    break;
                case NodeType.ArrayLeafObject:
                case NodeType.StructLeafObject:
                    string objectValue = objectIndexValue ?? scalarValue;
                    if (!int.TryParse(objectValue, out int objectIndex) || objectIndex != 0 && !CurrentLoadedExport.FileRef.IsEntry(objectIndex))
                    {
                        return ShowInvalidInlineValue("Enter 0 or a valid entry index from this package.");
                    }
                    data.OverwriteRange(offset, EndianBitConverter.GetBytes(objectIndex, endian));
                    break;
                case NodeType.ArrayLeafName:
                case NodeType.ArrayLeafEnum:
                case NodeType.StructLeafName:
                case NodeType.StructLeafEnum:
                    if (!TryResolveInlineName(nameValue, out int nameIndex) || !int.TryParse(nameNumberValue, out int nameNumber) || nameNumber < 0)
                    {
                        return ShowInvalidInlineValue("Select a valid package name and enter a non-negative instance number.");
                    }
                    data.OverwriteRange(offset, EndianBitConverter.GetBytes(nameIndex, endian));
                    data.OverwriteRange(offset + 4, EndianBitConverter.GetBytes(nameNumber, endian));
                    break;
                case NodeType.Guid:
                    if (!Guid.TryParse(scalarValue, out Guid guidValue))
                    {
                        return ShowInvalidInlineValue("Enter a valid GUID.");
                    }
                    using (var stream = new MemoryStream(data))
                    using (var writer = new EndianWriter(stream) { Endian = endian })
                    {
                        writer.BaseStream.JumpTo(offset);
                        writer.WriteGuid(guidValue);
                    }
                    break;
                default:
                    return false;
            }

            CurrentLoadedExport.Data = data;
            return true;
        }

        private bool TryResolveInlineName(string name, out int nameIndex)
        {
            nameIndex = string.IsNullOrWhiteSpace(name) ? -1 : CurrentLoadedExport.FileRef.findName(name);
            if (nameIndex >= 0)
            {
                return true;
            }

            string input = $"The name \"{name}\" does not exist in the current loaded package.\nIf you'd like to add this name, press enter below, or change the name to what you would like it to be.";
            string result = PromptDialog.Prompt(Window.GetWindow(this), input, "Enter new name", name);
            if (string.IsNullOrWhiteSpace(result))
            {
                return false;
            }

            nameIndex = CurrentLoadedExport.FileRef.FindNameOrAdd(result);
            return true;
        }

        private static bool ShowInvalidInlineValue(string message)
        {
            MessageBox.Show(message, "Invalid value", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        public static bool IsNativePropertyType(string classname)
        {
            switch (classname)
            {
                case "IntProperty":
                case "BoolProperty":
                case "ArrayProperty":
                case "FloatProperty":
                case "ClassProperty":
                case "ByteProperty":
                case "StrProperty":
                case "NameProperty":
                case "StringRefProperty":
                case "StructProperty":
                case "ComponentProperty":
                case "ObjectProperty":
                case "DelegateProperty":
                case "InterfaceProperty":
                    return true;
                default:
                    return false;
            }
        }

        private BinInterpNode PerformScanBackground(BinInterpNode topLevelTree, int binarystart)
        {
            if (CurrentLoadedExport == null) return topLevelTree; //Could happen due to multithread
            try
            {
                var subNodes = new List<ITreeItem>();
                topLevelTree.Items = subNodes;
                bool isGenericScan = false;

                int netIndexOffset = 0;
                if (CurrentLoadedExport.HasStack)
                {
                    subNodes.AddRange(StartStackScan(out netIndexOffset));
                }



                //pre-property binary
                switch (CurrentLoadedExport.ClassName)
                {
                    case "DominantSpotLightComponent":
                    case "DominantDirectionalLightComponent":
                        subNodes.AddRange(StartDominantLightScan());
                        break;
                }

                if (CurrentLoadedExport.TemplateOwnerClassIdx is var toci and >= 0)
                {
                    int n = EndianReader.ToInt32(CurrentLoadedExport.DataReadOnly[toci..], CurrentLoadedExport.FileRef.Endian);
                    subNodes.Add(new BinInterpNode(toci, $"TemplateOwnerClass: #{n} {CurrentLoadedExport.FileRef.GetEntryString(n)}", NodeType.StructLeafObject) { Length = 4 });
                    IEntry parent = CurrentLoadedExport.Parent;
                    while (parent is not null)
                    {
                        if (parent is ExportEntry { IsDefaultObject: true })
                        {
                            var dataReadOnly = CurrentLoadedExport.DataReadOnly;
                            string templateNameString = Pcc.GetNameEntry(EndianReader.ToInt32(dataReadOnly[(toci + 4)..], CurrentLoadedExport.FileRef.Endian));
                            var templateName = new NameReference(templateNameString, EndianReader.ToInt32(dataReadOnly[(toci + 8)..], CurrentLoadedExport.FileRef.Endian));
                            subNodes.Add(new BinInterpNode(toci + 4, $"TemplateName: {templateName.Instanced}", NodeType.StructLeafName) { Length = 8 });
                            break;
                        }
                        parent = parent.Parent;
                    }
                }
                else
                {
                    int netIndex = EndianReader.ToInt32(CurrentLoadedExport.DataReadOnly[netIndexOffset..], CurrentLoadedExport.FileRef.Endian);
                    subNodes.Add(new BinInterpNode(netIndexOffset, $"NetIndex: {netIndex}", NodeType.StructLeafInt) { Length = 4 });
                }

                if (!CurrentLoadedExport.IsDefaultObject)
                {
                    string className = CurrentLoadedExport.ClassName;
                    switch (className)
                    {
                        case "ShaderCache":
                            subNodes.AddRange(StartShaderCacheScanStream(ref binarystart));
                            return topLevelTree;
                        case "ShaderCachePayload": //Consoles
                            subNodes.AddRange(StartShaderCachePayloadScanStream(ref binarystart));
                            return topLevelTree;
                    }
                    if (CurrentLoadedExport.IsA("BioPawn"))
                    {
                        className = "BioPawn";
                    }
                    var data = CurrentLoadedExport.Data;
                    switch (className)
                    {
                        case "IntProperty":
                        case "BoolProperty":
                        case "ArrayProperty":
                        case "FloatProperty":
                        case "ClassProperty":
                        case "BioMask4Property":
                        case "ByteProperty":
                        case "StrProperty":
                        case "NameProperty":
                        case "StringRefProperty":
                        case "StructProperty":
                        case "ComponentProperty":
                        case "ObjectProperty":
                        case "DelegateProperty":
                        case "MapProperty":
                        case "InterfaceProperty":
                            subNodes.AddRange(StartPropertyScan(data, ref binarystart));
                            break;
                        case "BioDynamicAnimSet":
                            subNodes.AddRange(StartBioDynamicAnimSetScan(data, ref binarystart));
                            break;
                        case "BioSquadCombat":
                            if (CurrentLoadedExport != null &&
                                CurrentLoadedExport.Game.IsGame1()) // Only game 1 has binary data
                            {
                                subNodes.AddRange(StartBioSquadCombatScan(data, ref binarystart));
                            }

                            break;
                        case "ObjectRedirector":
                            subNodes.AddRange(StartObjectRedirectorScan(data, ref binarystart));
                            break;
                        case "MetaData":
                            subNodes.AddRange(StartMetaDataScan(data, ref binarystart));
                            break;
                        case "TextBuffer":
                            subNodes.AddRange(StartTextBufferScan(data, binarystart));
                            break;
                        case "WwiseStream":
                            subNodes.AddRange(Scan_WwiseStream(data));
                            break;
                        case "WwiseBank":
                            BuildWwiseStreamIdMap();
                            subNodes.AddRange(new WwiseBankScans(WwiseStreamIdMap).Scan_WwiseBank(data, CurrentLoadedExport));
                            break;
                        case "WwiseEvent":
                            subNodes.AddRange(Scan_WwiseEvent(data, ref binarystart));
                            break;
                        case "Bio2DA":
                        case "Bio2DANumberedRows":
                            subNodes.AddRange(Scan_Bio2DA(data));
                            break;
                        case "BioStage":
                            subNodes.AddRange(StartBioStageScan(data, ref binarystart));
                            break;
                        case "BioTlkFileSet":
                            subNodes.AddRange(StartBioTlkFileSetScan(data, ref binarystart));
                            break;
                        case "Class":
                            subNodes.AddRange(StartClassScan(data));
                            break;
                        case "Enum":
                            subNodes.AddRange(StartEnumScan(data, ref binarystart));
                            break;
                        case "Const":
                            subNodes.AddRange(StartConstScan(data, ref binarystart));
                            break;
                        case "Function":
                            subNodes.AddRange(StartFunctionScan(data, ref binarystart));
                            break;
                        case "GuidCache":
                            subNodes.AddRange(StartGuidCacheScan(data, ref binarystart));
                            break;
                        case "World":
                            subNodes.AddRange(StartWorldScan(data, ref binarystart));
                            break;
                        case "Model":
                            subNodes.AddRange(StartModelScan(data, ref binarystart));
                            break;
                        case "Polys":
                            subNodes.AddRange(StartPolysScan(data, ref binarystart));
                            break;
                        case "Level":
                            subNodes.AddRange(StartLevelScan(data, ref binarystart));
                            break;
                        case "DecalMaterial":
                        case "Material":
                            subNodes.AddRange(StartMaterialScan(data, ref binarystart));
                            break;
                        case "MaterialInstanceConstant":
                        case "BioMaterialInstanceConstant":
                        case "MaterialInstanceTimeVarying":
                            subNodes.AddRange(StartMaterialInstanceScan(data, ref binarystart));
                            break;
                        case "PrefabInstance":
                            subNodes.AddRange(StartPrefabInstanceScan(data, ref binarystart));
                            break;
                        case "SkeletalMesh":
                        case "BioSocketSupermodel":
                            subNodes.AddRange(StartSkeletalMeshScan(data, ref binarystart));
                            break;
                        case "StaticMeshCollectionActor":
                            subNodes.AddRange(StartStaticMeshCollectionActorScan(data, ref binarystart));
                            break;
                        case "FracturedStaticMesh":
                            subNodes.AddRange(StartFracturedStaticMeshScan(data, ref binarystart));
                            break;
                        case "StaticMesh":
                            subNodes.AddRange(StartStaticMeshScan(data, ref binarystart));
                            break;
                        case "CoverMeshComponent":
                        case "InteractiveFoliageComponent":
                        case "SplineMeshComponent":
                        case "FracturedStaticMeshComponent":
                        case "StaticMeshComponent":
                            subNodes.AddRange(StartStaticMeshComponentScan(data, ref binarystart));
                            break;
                        case "StaticLightCollectionActor":
                            subNodes.AddRange(StartStaticLightCollectionActorScan(data, ref binarystart));
                            break;
                        case "Texture2D":
                        case "LightMapTexture2D":
                        case "ShadowMapTexture2D":
                        case "TextureFlipBook":
                        case "TerrainWeightMapTexture":
                        case "TextureCube":
                        case "TextureRenderTarget2D":
                            subNodes.AddRange(StartTextureBinaryScan(data, binarystart));
                            break;
                        case "ShadowMap1D":
                            subNodes.AddRange(StartShadowMap1DScan(data, binarystart));
                            break;
                        case "State":
                            subNodes.AddRange(StartStateScan(data, ref binarystart));
                            break;
                        case "TextureMovie":
                            subNodes.AddRange(StartTextureMovieScan(data, ref binarystart));
                            break;
                        case "BioGestureRuntimeData":
                            subNodes.AddRange(StartBioGestureRuntimeDataScan(data, ref binarystart));
                            break;
                        case "ScriptStruct":
                            subNodes.AddRange(StartScriptStructScan(data, ref binarystart));
                            break;
                        case "SoundCue":
                            subNodes.AddRange(StartSoundCueScan(data, ref binarystart));
                            break;
                        case "BioSoundNodeWaveStreamingData":
                            subNodes.AddRange(StartBioSoundNodeWaveStreamingDataScan(data, ref binarystart));
                            break;
                        case "SoundNodeWave":
                            subNodes.AddRange(StartSoundNodeWaveScan(data, ref binarystart));
                            break;
                        case "BioStateEventMap":
                            subNodes.AddRange(StartBioStateEventMapScan(data, ref binarystart));
                            break;
                        case "BioCodexMap":
                            subNodes.AddRange(StartBioCodexMapScan(data, ref binarystart));
                            break;
                        case "BioQuestMap":
                            subNodes.AddRange(StartBioQuestMapScan(data, ref binarystart));
                            break;
                        case "BioConsequenceMap":
                            subNodes.AddRange(StartBioStateEventMapScan(data, ref binarystart));
                            break;
                        case "FaceFXAnimSet":
                            subNodes.AddRange(StartFaceFXAnimSetScan(data, ref binarystart));
                            break;
                        case "FaceFXAsset":
                            subNodes.AddRange(StartFaceFXAssetScan(data, ref binarystart));
                            break;
                        case "AnimSequence":
                            subNodes.AddRange(StartAnimSequenceScan(data, ref binarystart));
                            break;
                        case "DirectionalLightComponent":
                        case "PointLightComponent":
                        case "SkyLightComponent":
                        case "SphericalHarmonicLightComponent":
                        case "SpotLightComponent":
                        case "DominantSpotLightComponent":
                        case "DominantPointLightComponent":
                        case "DominantDirectionalLightComponent":
                            subNodes.AddRange(StartLightComponentScan(data, binarystart));
                            break;
                        case "RB_BodySetup":
                            subNodes.AddRange(StartRB_BodySetupScan(data, ref binarystart));
                            break;
                        case "BrushComponent":
                            subNodes.AddRange(StartBrushComponentScan(data, ref binarystart));
                            break;
                        case "ModelComponent":
                            subNodes.AddRange(StartModelComponentScan(data, ref binarystart));
                            break;
                        case "BioPawn":
                            subNodes.AddRange(StartBioPawnScan(data, ref binarystart));
                            break;
                        case "PhysicsAssetInstance":
                            subNodes.AddRange(StartPhysicsAssetInstanceScan(data, ref binarystart));
                            break;
                        case "CookedBulkDataInfoContainer":
                            subNodes.AddRange(StartCookedBulkDataInfoContainerScan(data, ref binarystart));
                            break;
                        case "BioDecalComponent":
                        case "DecalComponent":
                            subNodes.AddRange(StartDecalComponentScan(data, ref binarystart));
                            break;
                        case "Terrain":
                            subNodes.AddRange(StartTerrainScan(data, ref binarystart));
                            break;
                        case "TerrainComponent":
                            subNodes.AddRange(StartTerrainComponentScan(data, ref binarystart));
                            break;
                        case "FluidSurfaceComponent":
                            subNodes.AddRange(StartFluidSurfaceComponentScan(data, ref binarystart));
                            break;
                        case "ForceFeedbackWaveform":
                            subNodes.AddRange(StartForceFeedbackWaveformScan(data, ref binarystart));
                            break;
                        case "MorphTarget":
                            subNodes.AddRange(StartMorphTargetScan(data, ref binarystart));
                            break;
                        case "BioMorphFace":
                            subNodes.AddRange(StartBioMorphFaceScan(data, ref binarystart));
                            break;
                        case "SFXMorphFaceFrontEndDataSource":
                            subNodes.AddRange(StartSFXMorphFaceFrontEndDataSourceScan(data, ref binarystart));
                            break;
                        case "BioCreatureSoundSet":
                            subNodes.AddRange(StartBioCreatureSoundSetScan(data, ref binarystart));
                            break;
                        case "BioGestureRulesData":
                            subNodes.AddRange(StartBioGestureRulesDataScan(data, ref binarystart));
                            break;
                        case "BioPersistentCookerData":
                            subNodes.AddRange(StartBioPersistentCookerDataScan(data, ref binarystart));
                            break;
                        case "BioInert":
                            subNodes.AddRange(StartBioInertScan(data, ref binarystart));
                            break;
                        default:
                            if (!CurrentLoadedExport.HasStack)
                            {
                                isGenericScan = true;
                                subNodes.AddRange(StartGenericScan(data, ref binarystart));
                            }

                            break;
                    }
                }
                GenericEditorSetVisibility = isGenericScan ? Visibility.Visible : Visibility.Collapsed;
                foreach (ITreeItem o in subNodes)
                {
                    if (o is BinInterpNode b)
                    {
                        b.RemoveNullNodes();
                        b.Parent = topLevelTree;
                    }
                }
            }
            catch (Exception ex)
            {
                topLevelTree.Items.Add(new BinInterpNode(ex.FlattenException()));
            }
            return topLevelTree;
        }

        private bool AttemptSelectEntryWithOffset(IEnumerable<ITreeItem> subNodes, int offset)
        {
            var binNodes = subNodes.OfType<BinInterpNode>().OrderBy(o => o.Offset);
            BinInterpNode closestOffset = null;
            
            foreach (BinInterpNode b in binNodes)
            {
                if (b.Offset == offset)
                {
                    b.IsProgramaticallySelecting = true;
                    b.IsSelected = true;
                    return true;
                }
                
                if(b.Offset > offset && closestOffset is not null)
                {
                    break;
                }
                
                if (b.Offset < offset)
                {
                    closestOffset = b;
                }
            }

            if (closestOffset is null) return false;
            
            if (closestOffset.Items is null) // Handle offset being inside a leaf node with no children
            {
                closestOffset.IsProgramaticallySelecting = true;
                closestOffset.IsSelected = true;
                return true;
            }
            if(AttemptSelectEntryWithOffset(closestOffset.Items, offset))
            {
                closestOffset.IsExpanded = true;
                return true;
            }

            return false;
        }
        internal void SetHexboxSelectedOffset(int v)
        {
            if (BinaryInterpreter_Hexbox != null)
            {
                BinaryInterpreter_Hexbox.SelectionStart = v;
                BinaryInterpreter_Hexbox.SelectionLength = 1;
            }
        }

        internal void SelectReferenceIssue(ReferenceIssue issue)
        {
            if (!ReferenceEquals(issue.Entry, CurrentLoadedExport))
            {
                return;
            }
            pendingReferenceIssue = issue;
            referenceSelectionVersion++;
            if (isBinaryScanRunning)
            {
                return;
            }
            if (LoadedContent_Panel.Visibility != Visibility.Visible)
            {
                StartBinaryScan();
                return;
            }
            SelectPendingReferenceIssue();
        }

        private void SelectPendingReferenceIssue()
        {
            var issue = pendingReferenceIssue;
            pendingReferenceIssue = null;
            if (issue is null || !ReferenceEquals(issue.Entry, CurrentLoadedExport))
            {
                return;
            }
            var nodes = TreeViewItems.SelectMany(FlattenBinaryNodes).ToList();
            int? targetOffset = issue.Offset;
            if (targetOffset is null && issue.ReferencedUIndex is int referencedUIndex)
            {
                // Older binary converters sometimes serialize an object reference as an ordinary integer.
                // The interpreter can still locate it if there is exactly one matching object-reference field.
                var candidates = nodes.Where(candidate => candidate.Tag is NodeType.ArrayLeafObject or NodeType.StructLeafObject or NodeType.ObjectProperty
                    && candidate.Offset >= 0 && candidate.Offset <= CurrentLoadedExport.DataSize - sizeof(int)
                    && EndianReader.ToInt32(CurrentLoadedExport.DataReadOnly, candidate.Offset, CurrentLoadedExport.FileRef.Endian) == referencedUIndex)
                    .Select(candidate => candidate.Offset).Distinct().ToList();
                if (candidates.Count == 1)
                {
                    targetOffset = candidates[0];
                }
            }
            if (targetOffset is not int offset || offset < 0 || offset > CurrentLoadedExport.DataSize - sizeof(int))
            {
                return;
            }
            // The list may predate an edit. Do not navigate to a different field that has moved into this offset.
            if (issue.ReferencedUIndex is int reference
                && EndianReader.ToInt32(CurrentLoadedExport.DataReadOnly, offset, CurrentLoadedExport.FileRef.Endian) != reference)
            {
                return;
            }

            var node = nodes.LastOrDefault(candidate => candidate.Offset == offset);
            if (node is not null)
            {
                for (var parent = node.Parent; parent is not null; parent = parent.Parent)
                {
                    parent.IsExpanded = true;
                }
                ExportEntry selectedExport = CurrentLoadedExport;
                int selectedScanVersion = binaryScanVersion;
                int selectedReferenceVersion = referenceSelectionVersion;
                // The expanded containers must exist before selection. Use this control's dispatcher,
                // as RestoreTreeState does, rather than the shared tree-helper operation queue.
                Dispatcher.BeginInvoke(() =>
                {
                    if (selectedScanVersion != binaryScanVersion
                        || selectedReferenceVersion != referenceSelectionVersion
                        || !ReferenceEquals(CurrentLoadedExport, selectedExport)
                        || offset > selectedExport.DataSize - sizeof(int)
                        || issue.ReferencedUIndex is int expectedReference
                        && EndianReader.ToInt32(selectedExport.DataReadOnly, offset, selectedExport.FileRef.Endian) != expectedReference)
                    {
                        return;
                    }
                    node.IsProgramaticallySelecting = false;
                    node.IsSelected = true;
                    SetHexboxSelectedOffset(offset);
                    BinaryInterpreter_Hexbox.SelectionLength = sizeof(int);
                }, DispatcherPriority.Loaded);
            }
            SetHexboxSelectedOffset(offset);
            BinaryInterpreter_Hexbox.SelectionLength = sizeof(int);
        }

        private static IEnumerable<BinInterpNode> FlattenBinaryNodes(BinInterpNode node)
        {
            yield return node;
            foreach (var child in node.Items.OfType<BinInterpNode>())
            {
                foreach (var descendant in FlattenBinaryNodes(child))
                {
                    yield return descendant;
                }
            }
        }

        public override void UnloadExport()
        {
            binaryScanVersion++;
            isBinaryScanRunning = false;
            pendingReferenceIssue = null;
            //Todo: convert to this single byteprovider and clear bytes rather than instantiating new ones.
            BinaryInterpreter_Hexbox.ByteProvider = new ReadOptimizedByteProvider();
            TreeViewItems.ClearEx();
            WwiseStreamFilterText = null;
            WwiseStreamFilterVisibility = Visibility.Collapsed;
            if (CurrentLoadedExport != null && CurrentLoadedExport.DataSize > 20480)
            {
                //There was likely a large amount of nodes placed onto the UI
                //Lets free that memory once this export unloads
                //but we wait a few seconds to let the UI release everything
                //(Waiting for a render does not seem to release references)

                Action detach = null;
                var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };

                var handler = new EventHandler((s, args) =>
                {
                    GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                    GC.Collect();
                    // Note: When stop is called this DispatcherTimer handler will be GC'd (eventually). There is no need to unregister the event.
                    timer.Stop();
                    detach?.Invoke();
                });

                detach = () => timer.Tick -= handler; // No need for deregistering but just for safety let's do it.
                timer.Tick += handler;
                timer.Start();
            }
            CurrentLoadedExport = null;
            NotifySelectedTextureReferenceChanged(null);
        }

        private void BinaryInterpreter_SaveHexChanges_Click(object sender, RoutedEventArgs e)
        {
            if (BinaryInterpreter_Hexbox.ByteProvider is ReadOptimizedByteProvider provider)
            {
                CurrentLoadedExport.Data = provider.Span.ToArray();
            }
        }

        internal void SetParentNameList(ObservableCollectionExtended<IndexedName> namesList)
        {
            ParentNameList = namesList;
        }

        private void BinaryInterpreter_TreeViewSelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            NotifySelectedTextureReferenceChanged(BinaryInterpreter_TreeView.SelectedItem as BinInterpNode);
            BinaryInterpreter_Hexbox.UnhighlightAll();
            var SupportedEditorSetElements = new List<FrameworkElement>();
            switch (BinaryInterpreter_TreeView.SelectedItem)
            {
                case BinInterpNode bitve:
                    PreviousSelectedTreePath = GetTreePath(bitve) ?? PreviousSelectedTreePath;
                    int dataOffset = bitve.Offset;
                    if (dataOffset >= 0)
                    {
                        BinaryInterpreter_Hexbox.SelectionStart = dataOffset;
                        BinaryInterpreter_Hexbox.SelectionLength = 1;
                        if (bitve.Length > 0)
                        {
                            BinaryInterpreter_Hexbox.Highlight(dataOffset, bitve.Length);
                        }
                    }
                    switch (bitve.Tag)
                    {
                        case NodeType.ArrayLeafObject:
                        case NodeType.StructLeafObject:
                            if (dataOffset >= 0)
                            {
                                Value_TextBox.Text = EndianReader.ToInt32(CurrentLoadedExport.DataReadOnly, dataOffset, CurrentLoadedExport.FileRef.Endian).ToString();
                                SupportedEditorSetElements.Add(Value_TextBox);
                                SupportedEditorSetElements.Add(ParsedValue_TextBlock);
                            }
                            break;
                        case NodeType.StructLeafName:
                            TextSearch.SetTextPath(Value_ComboBox, "Name");
                            Value_ComboBox.IsEditable = true;

                            if (ParentNameList == null)
                            {
                                var indexedList = new List<object>();
                                for (int i = 0; i < CurrentLoadedExport.FileRef.Names.Count; i++)
                                {
                                    string nr = CurrentLoadedExport.FileRef.Names[i];
                                    indexedList.Add(new IndexedName(i, nr));
                                }
                                Value_ComboBox.ItemsSource = indexedList;
                            }
                            else
                            {
                                Value_ComboBox.ItemsSource = ParentNameList;
                            }
                            int nameIdx = EndianReader.ToInt32(CurrentLoadedExport.DataReadOnly, dataOffset, CurrentLoadedExport.FileRef.Endian);
                            int nameValueIndex = EndianReader.ToInt32(CurrentLoadedExport.DataReadOnly, dataOffset + 4, CurrentLoadedExport.FileRef.Endian);
                            string nameStr = CurrentLoadedExport.FileRef.GetNameEntry(nameIdx);
                            if (nameStr != "")
                            {
                                Value_ComboBox.SelectedIndex = nameIdx;
                                NameIndex_TextBox.Text = nameValueIndex.ToString();
                            }
                            else
                            {
                                Value_ComboBox.SelectedIndex = -1;
                                NameIndex_TextBox.Text = "";
                            }
                            SupportedEditorSetElements.Add(Value_ComboBox);
                            SupportedEditorSetElements.Add(NameIndexPrefix_TextBlock);
                            SupportedEditorSetElements.Add(NameIndex_TextBox);
                            break;
                        case NodeType.StructLeafInt:
                            //Todo: We can add different nodeTypes to trigger different ParsedValue parsers, 
                            //such as IntOffset. Enter in int, parse as hex
                            Value_TextBox.Text = EndianReader.ToInt32(CurrentLoadedExport.DataReadOnly, dataOffset, CurrentLoadedExport.FileRef.Endian).ToString();
                            SupportedEditorSetElements.Add(Value_TextBox);
                            break;
                        case NodeType.StructLeafFloat:
                            Value_TextBox.Text = EndianReader.ToSingle(CurrentLoadedExport.DataReadOnly, dataOffset, CurrentLoadedExport.FileRef.Endian).ToString();
                            SupportedEditorSetElements.Add(Value_TextBox);
                            break;
                        case NodeType.Guid:
                            Value_TextBox.Text = EndianReader.ToGuid(CurrentLoadedExport.DataReadOnly.Slice(dataOffset, 16), CurrentLoadedExport.FileRef.Endian).ToString();
                            SupportedEditorSetElements.Add(Value_TextBox);
                            break;
                    }
                    if (bitve.ArrayAddAlgorithm != BinInterpNode.ArrayPropertyChildAddAlgorithm.None)
                    {
                        AddArrayCount ??= 1;
                        AddArrayCount_UpDown.Value = AddArrayCount;
                        SupportedEditorSetElements.Add(AddArrayCount_UpDown);
                        SupportedEditorSetElements.Add(AddArrayElement_Button);
                        SupportedEditorSetElements.Add(EditorSet_Separator_LeftsideArray);
                    }
                    break;
                case UPropertyTreeViewEntry uptve:
                    if (uptve.Property != null)
                    {
                        var hexPos = uptve.Property.ValueOffset;
                        BinaryInterpreter_Hexbox.SelectionStart = hexPos;
                        BinaryInterpreter_Hexbox.SelectionLength = 1; //maybe change
                        switch (uptve.Property)
                        {
                            //case NoneProperty np:
                            //    Interpreter_Hexbox.Highlight(newSelectedItem.Property.ValueOffset - 4, 8);
                            //    return;
                            //case StructProperty sp:
                            //    break;
                            case ObjectProperty op:
                            case FloatProperty fp:
                            case IntProperty ip:
                                {
                                    if (uptve.UPParent.Property is StructProperty { IsImmutable: true })
                                    {
                                        BinaryInterpreter_Hexbox.Highlight(uptve.Property.ValueOffset, 4);
                                        return;
                                    }
                                    if (uptve.UPParent.Property is ArrayProperty<IntProperty> or ArrayProperty<FloatProperty> or ArrayProperty<ObjectProperty>)
                                    {
                                        BinaryInterpreter_Hexbox.Highlight(uptve.Property.ValueOffset, 4);
                                        return;
                                    }
                                }
                                //otherwise use the default
                                break;
                            case NameProperty np:
                                {
                                    if (uptve.UPParent.Property is StructProperty { IsImmutable: true })
                                    {
                                        BinaryInterpreter_Hexbox.Highlight(uptve.Property.ValueOffset, 8);
                                        return;
                                    }
                                    if (uptve.UPParent.Property is ArrayProperty<NameProperty>)
                                    {
                                        BinaryInterpreter_Hexbox.Highlight(uptve.Property.ValueOffset, 8);
                                        return;
                                    }
                                }
                                break;
                                //case EnumProperty ep:
                                //    BinaryInterpreter_Hexbox.Highlight(uptve.Property.ValueOffset - 32, uptve.Property.GetLength(CurrentLoadedExport.FileRef));
                                //    return;
                        }

                        BinaryInterpreter_Hexbox.Highlight(uptve.Property.StartOffset, uptve.Property.GetLength(CurrentLoadedExport.FileRef));
                    }
                    break;
            }

            //Hide the non-used controls
            foreach (FrameworkElement fe in EditorSetElements)
            {
                fe.Visibility = SupportedEditorSetElements.Contains(fe) ? Visibility.Visible : Visibility.Collapsed;
            }
            EditorSet_Separator.Visibility = SupportedEditorSetElements.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            Set_Button.Visibility = SupportedEditorSetElements.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void BinaryInterpreter_TreeView_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
        }

        private void BinaryInterpreter_ToggleHexboxWidth_Click(object sender, RoutedEventArgs e)
        {
            GridLength len = HexboxColumnDefinition.Width;
            if (len.Value < HexboxColumnDefinition.MaxWidth)
            {
                HexboxColumnDefinition.Width = new GridLength(HexboxColumnDefinition.MaxWidth);
            }
            else
            {
                HexboxColumnDefinition.Width = new GridLength(HexboxColumnDefinition.MinWidth);
            }
        }

        private void BinaryInterpreter_Loaded(object sender, RoutedEventArgs e)
        {
            this.bind(HexBoxMinWidthProperty, BinaryInterpreter_Hexbox, nameof(BinaryInterpreter_Hexbox.MinimumContentWidth));
            this.bind(HexBoxMaxWidthProperty, BinaryInterpreter_Hexbox, nameof(BinaryInterpreter_Hexbox.MaximumContentWidth));

            BinaryInterpreter_Hexbox.InsertActiveChanged -= BinaryInterpreter_Hexbox_InsertActiveChanged;
            BinaryInterpreter_Hexbox.InsertActiveChanged += BinaryInterpreter_Hexbox_InsertActiveChanged;
        }

        private void BinaryInterpreter_Hexbox_InsertActiveChanged(object sender, EventArgs e)
        {
            ToggleInsertMode_Button.IsChecked = BinaryInterpreter_Hexbox.InsertActive;
        }

        private void ToggleInsertMode_Click(object sender, RoutedEventArgs e)
        {
            BinaryInterpreter_Hexbox.InsertActive = ToggleInsertMode_Button.IsChecked == true;
        }

        private void hb1_SelectionChanged(object sender, EventArgs e)
        {
            int start = (int)BinaryInterpreter_Hexbox.SelectionStart;
            int len = (int)BinaryInterpreter_Hexbox.SelectionLength;
            int size = (int)BinaryInterpreter_Hexbox.ByteProvider.Length;
            try
            {
                var currentData = ((ReadOptimizedByteProvider)BinaryInterpreter_Hexbox.ByteProvider).Span;
                if (!currentData.IsEmpty && start != -1 && start < size)
                {
                    string s = $"Byte: {currentData[start]}"; //if selection is same as size this will crash.
                    if (start <= currentData.Length - 2)
                    {
                        ushort val = EndianReader.ToUInt16(currentData, start, CurrentLoadedExport.FileRef.Endian);
                        s += $", UShort: {val}";
                    }
                    if (start <= currentData.Length - 4)
                    {
                        int val = EndianReader.ToInt32(currentData, start, CurrentLoadedExport.FileRef.Endian);
                        s += $", Int: {val}";
                        float fval = EndianReader.ToSingle(currentData, start, CurrentLoadedExport.FileRef.Endian);
                        s += $", Float: {fval}";
                        if (CurrentLoadedExport.FileRef.IsName(val))
                        {
                            s += $", Name: {CurrentLoadedExport.FileRef.GetNameEntry(val)}";
                        }
                        if (CurrentLoadedExport.FileRef.GetEntry(val) is ExportEntry exp)
                        {
                            s += $", Export: {exp.ObjectName.Instanced}";
                        }
                        else if (CurrentLoadedExport.FileRef.GetEntry(val) is ImportEntry imp)
                        {
                            s += $", Import: {imp.ObjectName.Instanced}";
                        }
                    }
                    s += $" | Start=0x{start:X8} ";
                    if (len > 0)
                    {
                        s += $"Length=0x{len:X8} ";
                        s += $"End=0x{(start + len - 1):X8}";
                    }
                    StatusBar_LeftMostText.Text = s;
                    SelectedFileOffset = $"{CurrentLoadedExport.DataOffset + start:X8}";
                }
                else
                {
                    StatusBar_LeftMostText.Text = "Nothing Selected";
                }
            }
            catch
            {
                // ignored
            }
        }

        private void viewModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            interpreterMode = (InterpreterMode)GenericParsing_ComboBox.SelectedValue;
            StartBinaryScan();
        }

        private void ParseBinary_Button_Click(object sender, RoutedEventArgs e)
        {
            StartBinaryScan();
        }

        private void ByteShift_UpDown_ValueChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            if (!LoadingNewData)
            {
                StartBinaryScan();
            }
        }

        private void SetValue_Click(object sender, RoutedEventArgs e)
        {
            switch (BinaryInterpreter_TreeView.SelectedItem)
            {
                case BinInterpNode bitve:
                    TryWriteNodeValue(bitve, Value_TextBox.Text, Value_TextBox.Text, Value_ComboBox.Text, NameIndex_TextBox.Text);
                    break;
                case UPropertyTreeViewEntry uptve:
                    if (uptve.Property != null)
                    {
                        var hexPos = uptve.Property.ValueOffset;

                        /*
                        BinaryInterpreter_Hexbox.SelectionStart = hexPos;
                        BinaryInterpreter_Hexbox.SelectionLength = 1; //maybe change
                        switch (uptve.Property)
                        {
                            //case NoneProperty np:
                            //    Interpreter_Hexbox.Highlight(newSelectedItem.Property.ValueOffset - 4, 8);
                            //    return;
                            //case StructProperty sp:
                            //    break;
                            case ObjectProperty op:
                            case FloatProperty fp:
                            case IntProperty ip:
                                {
                                    if (uptve.Parent.Property is StructProperty p && p.IsImmutable)
                                    {
                                        BinaryInterpreter_Hexbox.Highlight(uptve.Property.ValueOffset, 4);
                                        return;
                                    }
                                    else if (uptve.Parent.Property is ArrayProperty<IntProperty> || uptve.Parent.Property is ArrayProperty<FloatProperty> || uptve.Parent.Property is ArrayProperty<ObjectProperty>)
                                    {
                                        BinaryInterpreter_Hexbox.Highlight(uptve.Property.ValueOffset, 4);
                                        return;
                                    }
                                }
                                //otherwise use the default
                                break;
                            case NameProperty np:
                                {
                                    if (uptve.Parent.Property is StructProperty p && p.IsImmutable)
                                    {
                                        BinaryInterpreter_Hexbox.Highlight(uptve.Property.ValueOffset, 8);
                                        return;
                                    }
                                    else if (uptve.Parent.Property is ArrayProperty<NameProperty>)
                                    {
                                        BinaryInterpreter_Hexbox.Highlight(uptve.Property.ValueOffset, 8);
                                        return;
                                    }
                                }
                                break;
                                //case EnumProperty ep:
                                //    BinaryInterpreter_Hexbox.Highlight(uptve.Property.ValueOffset - 32, uptve.Property.GetLength(CurrentLoadedExport.FileRef));
                                //    return;
                        }

                        BinaryInterpreter_Hexbox.Highlight(uptve.Property.StartOffset, uptve.Property.GetLength(CurrentLoadedExport.FileRef));
                        */
                    }
                    break;
            }
        }

        private void RemoveArrayElement_Button_Click(object sender, RoutedEventArgs e)
        {
        }

        private void AddArrayElement_Button_Click(object sender, RoutedEventArgs e)
        {
            if (BinaryInterpreter_TreeView.SelectedItem is BinInterpNode bitvi)
            {
                switch (bitvi.ArrayAddAlgorithm)
                {
                    case BinInterpNode.ArrayPropertyChildAddAlgorithm.FourBytes:
                        BinInterpNode container = bitvi;
                        if (container.Tag == NodeType.ArrayLeafObject)
                        {
                            container = (BinInterpNode)bitvi.Parent; //container
                        }
                        int numberToAdd = Math.Max(1, AddArrayCount ?? 1);
                        var dataCopy = CurrentLoadedExport.Data;
                        int countOffset = container.Offset;
                        int count = BitConverter.ToInt32(dataCopy, countOffset);

                        //Incrememnt Count
                        dataCopy.OverwriteRange(countOffset, BitConverter.GetBytes(count + numberToAdd));

                        //Insert new entry
                        List<byte> memList = dataCopy.ToList();
                        int offset = countOffset + ((count + 1) * 4); //will be at the very end of the list as it is now +1

                        memList.InsertRange(offset, Enumerable.Repeat((byte)0, numberToAdd * 4));
                        CurrentLoadedExport.Data = memList.ToArray();
                        break;
                }
            }
        }

        private void Value_TextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
        }

        private void ValueTextBox_KeyDown(object sender, KeyEventArgs e)
        {
        }

        public override void Dispose()
        {
            TreeViewItems.Clear();
            DispatcherHelper.EmptyQueue(); //this should force out references to us hopefully
            BinaryInterpreter_Hexbox = null;
        }

        private static void HideHexBoxChangedCallback(DependencyObject obj, DependencyPropertyChangedEventArgs e)
        {
            BinaryInterpreterWPF i = (BinaryInterpreterWPF)obj;
            if ((bool)e.NewValue)
            {
                i.hexBoxContainer.Visibility = i.HexProps_GridSplitter.Visibility = i.ToggleHexboxWidth_Button.Visibility = i.SaveHexChange_Button.Visibility = Visibility.Collapsed;
                i.HexboxColumn_GridSplitter_ColumnDefinition.Width = new GridLength(0);
                i.HexboxColumnDefinition.MinWidth = 0;
                i.HexboxColumnDefinition.MaxWidth = 0;
                i.HexboxColumnDefinition.Width = new GridLength(0);
            }
            else
            {
                i.hexBoxContainer.Visibility = i.HexProps_GridSplitter.Visibility = i.ToggleHexboxWidth_Button.Visibility = i.SaveHexChange_Button.Visibility = Visibility.Visible;
                i.HexboxColumnDefinition.Width = new GridLength(i.HexBoxMinWidth);
                i.HexboxColumn_GridSplitter_ColumnDefinition.Width = new GridLength(1);
                i.HexboxColumnDefinition.bind(ColumnDefinition.MinWidthProperty, i, nameof(HexBoxMinWidth));
                i.HexboxColumnDefinition.bind(ColumnDefinition.MaxWidthProperty, i, nameof(HexBoxMaxWidth));
            }
        }

        private static void SubstituteImageForHexBoxChangedCallback(DependencyObject obj, DependencyPropertyChangedEventArgs e)
        {
            // The hex box is native WPF, so busy overlays draw over it directly. Nothing to substitute.
        }

        private void CopyTree_Button_OnClick(object sender, RoutedEventArgs e)
        {
            if (TreeViewItems.Count > 0)
            {
                try
                {
                    using (StringWriter stringoutput = new StringWriter())
                    {
                        TreeViewItems[0].PrintPretty("", stringoutput, true, CurrentLoadedExport);
#if DEBUG
                        //Uncomment this to write it out to disk. sometimes pasting big text busts things
                        //File.WriteAllText(@"C:\users\public\bincopy.txt", stringoutput.ToString());
#endif
                        Clipboard.SetDataObject(stringoutput.ToString(), false);
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show("Unable to copy to clipboard: " + ex.Message);
                }
            }
        }
    }
}
