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
            if (CurrentLoadedExport is not { } export || BinaryInterpreter_TreeView.SelectedItem is not BinInterpNode b)
            {
                return;
            }
            int pos = b.Offset;
            var data = export.DataReadOnly;
            if (pos < 0 || pos > data.Length - 16)
            {
                return;
            }
            var g = EndianReader.ToGuid(data.Slice(pos, 16), export.FileRef.Endian);
            try
            {
                Clipboard.SetText(g.ToString().Replace(" ", ""));
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Binary Interpreter: Could not copy GUID to clipboard: {ex.Message}");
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
            if (CurrentLoadedExport is null)
            {
                return;
            }
            if (BinaryInterpreter_TreeView.SelectedItem is BinInterpNode b && IsObjectNodeType(b))
            {
                if (GetReferenceEntry(b) is { } entry)
                {
                    var p = new PackageEditorWindow();
                    p.Show();
                    if (!string.IsNullOrEmpty(entry.FileRef.FilePath))
                    {
                        p.LoadFile(entry.FileRef.FilePath, entry.UIndex);
                    }
                    else
                    {
                        p.LoadEntry(entry);
                    }
                    p.Activate(); //bring to front
                }
            }
        }

        private void FindDefinitionOfImport()
        {
            if (CurrentLoadedExport is null)
            {
                return;
            }
            if (BinaryInterpreter_TreeView.SelectedItem is BinInterpNode b && IsImportObjectNodeType(b))
            {
                if (GetReferenceEntry(b) is ImportEntry import)
                {
                    if (HostingControl is not null)
                    {
                        HostingControl.IsBusy = true;
                        HostingControl.BusyText = "Attempting to find source of import...";
                    }
                    Task.Run(() =>
                    {
                        using var cache = new PackageCache();
                        return EntryImporter.ResolveImport(import, cache);
                    }).ContinueWithOnUIThread(prevTask =>
                    {
                        if (HostingControl is not null) HostingControl.IsBusy = false;
                        if (prevTask.IsFaulted)
                        {
                            MessageBox.Show($"Failed to resolve import definition: {prevTask.Exception?.GetBaseException().Message}");
                            return;
                        }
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
            if (CurrentLoadedExport is null)
            {
                return false;
            }
            if (nodeobj is BinInterpNode b && IsObjectNodeType(nodeobj))
            {
                return GetReferenceEntry(b) is ImportEntry;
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
            if (string.IsNullOrEmpty(SelectedFileOffset))
            {
                return;
            }
            try
            {
                Clipboard.SetText(SelectedFileOffset);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Binary Interpreter: Could not copy file offset to clipboard: {ex.Message}");
            }
        }

        private bool OffsetIsSelected(object obj)
        {
            return BinaryInterpreter_Hexbox?.SelectionStart >= 0 && !string.IsNullOrEmpty(SelectedFileOffset);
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

        private IMEPackage PreviousLoadedFileRef;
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
        private DispatcherTimer _deferredGcTimer;
        private bool _isLoadedInitialized;

        public override void LoadExport(ExportEntry exportEntry)
        {
            binaryScanVersion++;
            isBinaryScanRunning = false;
            pendingReferenceIssue = null;
            if (CurrentLoadedExport?.FileRef != exportEntry.FileRef)
            {
                InlineNameChoices = null;
            }
            bool isReloadingCurrentExport = ReferenceEquals(CurrentLoadedExport?.FileRef, exportEntry.FileRef) && CurrentLoadedExport.UIndex == exportEntry.UIndex;
            if (!isReloadingCurrentExport)
            {
                PreviousSelectedTreePath = null;
                ClearPendingInlineEditorRestore();
            }
            PreviousExpandedTreePaths.Clear();
            LoadingNewData = true;
            ByteShift_UpDown.Value = 0;
            if (CurrentLoadedExport != null)
            {
                PreviousLoadedFileRef = CurrentLoadedExport.FileRef;
                PreviousLoadedUIndex = CurrentLoadedExport.UIndex;
                if (isReloadingCurrentExport)
                {
                    CaptureTreeState();
                }
            }
            else
            {
                PreviousLoadedFileRef = null;
                PreviousLoadedUIndex = -1;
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
            if (target is null)
            {
                return null;
            }

            // O(depth) bottom-up traversal when Parent links are populated.
            var indices = new Stack<int>();
            ITreeItem current = target;
            while (current.Parent is BinInterpNode parent)
            {
                int childIndex = parent.Items.IndexOf(current);
                if (childIndex < 0)
                {
                    indices.Clear();
                    break;
                }
                indices.Push(childIndex);
                current = parent;
            }

            if (current.Parent is null)
            {
                int rootIndex = current is BinInterpNode rootNode ? TreeViewItems.IndexOf(rootNode) : -1;
                if (rootIndex >= 0)
                {
                    indices.Push(rootIndex);
                    return string.Join('/', indices);
                }
            }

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
            var scanMode = interpreterMode;
            int scanByteShift = ByteShiftUpDownValue.GetValueOrDefault();
            isBinaryScanRunning = true;
            OnDemand_Title_TextBlock.Text = "Parsing binary";
            OnDemand_Subtext_TextBlock.Text = "Please wait";
            ParseBinary_Button.Visibility = Visibility.Collapsed;
            ParseBinary_Spinner.Visibility = Visibility.Visible;
            BinaryInterpreter_Hexbox.ByteProvider = scannedExport.GetByteProvider();
            hb1_SelectionChanged(BinaryInterpreter_Hexbox, EventArgs.Empty);//reassigning the ByteProvider won't trigger this, leaving old info in statusbar
            int binarystart = 0;
            if (scannedExport.ClassName != "Class")
            {
                binarystart = scannedExport.propsEnd();
            }

            //top node will always be of this element type.
            var topLevelTree = new BinInterpNode
            {
                Header = $"{binarystart:X4} : {scannedExport.InstancedFullPath} - Binary start",
                Tag = NodeType.Root,
                Offset = binarystart,
                IsExpanded = true
            };
            //BinaryInterpreter_TreeView.Items.Add(topLevelTree);

            Task.Run(() => PerformScanBackground(scannedExport, topLevelTree, binarystart, scanMode, scanByteShift))
                .ContinueWithOnUIThread(prevTask =>
                {
                    if (scanVersion != binaryScanVersion || !ReferenceEquals(CurrentLoadedExport, scannedExport))
                    {
                        return;
                    }
                    isBinaryScanRunning = false;
                    BinInterpNode result;
                    bool isGenericScan = false;
                    if (prevTask.IsFaulted)
                    {
                        topLevelTree.Items.Add(new BinInterpNode(prevTask.Exception?.GetBaseException().FlattenException() ?? "Error parsing binary data."));
                        result = topLevelTree;
                    }
                    else
                    {
                        (result, isGenericScan) = prevTask.Result;
                    }

                    GenericEditorSetVisibility = isGenericScan ? Visibility.Visible : Visibility.Collapsed;
                    OnDemand_Panel.Visibility = Visibility.Collapsed;
                    LoadedContent_Panel.Visibility = Visibility.Visible;
                    InitializeInlineEditors(result);
                    bool isReloadingSameExport = ReferenceEquals(PreviousLoadedFileRef, scannedExport.FileRef)
                                                 && PreviousLoadedUIndex == scannedExport.UIndex;
                    _suppressTextureSelectionChanged = isReloadingSameExport;
                    try
                    {
                        TreeViewItems.Replace(result);
                        if (!string.IsNullOrWhiteSpace(WwiseStreamFilterText))
                        {
                            ApplyWwiseStreamFilter();
                        }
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

        private static void WireParentLinks(BinInterpNode node)
        {
            var items = node.Items;
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i] is BinInterpNode child)
                {
                    child.Parent = node;
                    WireParentLinks(child);
                }
            }
        }

        private void InitializeInlineEditors(BinInterpNode node)
        {
            if (node is null || CurrentLoadedExport is null)
            {
                return;
            }

            if (node.IsInlineEditable && !node.IsInlineEditing)
            {
                BeginInlineEdit(node);
            }

            node.OnExpandedInitializeChildren = InitializeChildInlineEditorsOnExpand;

            if (node.IsExpanded)
            {
                InitializeDirectChildrenInlineEditors(node);
            }
        }

        private void InitializeChildInlineEditorsOnExpand(BinInterpNode node)
        {
            if (CurrentLoadedExport is null)
            {
                return;
            }
            InitializeDirectChildrenInlineEditors(node);
        }

        private void InitializeDirectChildrenInlineEditors(BinInterpNode node)
        {
            if (node.AreChildInlineEditorsInitialized)
            {
                return;
            }

            node.AreChildInlineEditorsInitialized = true;
            var items = node.Items;
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i] is BinInterpNode child)
                {
                    child.Parent = node;
                    InitializeInlineEditors(child);
                }
            }
        }

        private IReadOnlyList<IndexedName> GetSharedNameChoices()
        {
            if (ParentNameList is not null)
            {
                return ParentNameList;
            }
            if (CurrentLoadedExport?.FileRef is not { } package)
            {
                return [];
            }
            if (InlineNameChoices is null || InlineNameChoices.Count != package.Names.Count)
            {
                InlineNameChoices = package.Names.Select((name, index) => new IndexedName(index, name)).ToList();
            }
            return InlineNameChoices;
        }

        private void BeginInlineEdit(BinInterpNode node)
        {
            if (node is null || CurrentLoadedExport is not { } export)
            {
                return;
            }

            int offset = node.Offset;
            var data = export.DataReadOnly;
            var endian = export.FileRef.Endian;
            switch (node.Tag)
            {
                case NodeType.ArrayLeafInt:
                case NodeType.StructLeafInt:
                    if (offset < 0 || offset > data.Length - sizeof(int)) return;
                    node.InlineEditorValue = EndianReader.ToInt32(data, offset, endian).ToString();
                    break;
                case NodeType.ArrayLeafFloat:
                case NodeType.StructLeafFloat:
                    if (offset < 0 || offset > data.Length - sizeof(float)) return;
                    node.InlineEditorValue = EndianReader.ToSingle(data, offset, endian).ToString();
                    break;
                case NodeType.ArrayLeafBool:
                    if (offset < 0 || offset >= data.Length) return;
                    node.InlineEditorValue = (data[offset] != 0).ToString();
                    break;
                case NodeType.StructLeafBool:
                    if (offset < 0 || offset > data.Length - sizeof(int)) return;
                    node.InlineEditorValue = (EndianReader.ToInt32(data, offset, endian) != 0).ToString();
                    break;
                case NodeType.ArrayLeafByte:
                case NodeType.StructLeafByte:
                    if (offset < 0 || offset >= data.Length) return;
                    node.InlineEditorValue = data[offset].ToString();
                    break;
                case NodeType.Guid:
                    if (offset < 0 || offset > data.Length - 16) return;
                    node.InlineEditorValue = EndianReader.ToGuid(data.Slice(offset, 16), endian).ToString();
                    break;
                case NodeType.ArrayLeafObject:
                case NodeType.StructLeafObject:
                    int objectIndex;
                    if (node.MaterialTexture is { } matTex)
                    {
                        objectIndex = matTex.ReadIndex();
                        node.InlineObjectIndexValue = objectIndex.ToString();
                        node.InlineObjectDisplayValue = objectIndex == 0 ? "None" : matTex.Material.FileRef.GetEntryString(objectIndex);
                    }
                    else
                    {
                        if (offset < 0 || offset > data.Length - sizeof(int)) return;
                        objectIndex = EndianReader.ToInt32(data, offset, endian);
                        node.InlineObjectIndexValue = objectIndex.ToString();
                        node.InlineObjectDisplayValue = GetInlineObjectDisplayText(objectIndex);
                    }
                    break;
                case NodeType.ArrayLeafName:
                case NodeType.ArrayLeafEnum:
                case NodeType.StructLeafName:
                case NodeType.StructLeafEnum:
                    if (offset < 0 || offset > data.Length - 8) return;
                    int nameIndex = EndianReader.ToInt32(data, offset, endian);
                    int nameNumber = EndianReader.ToInt32(data, offset + 4, endian);
                    node.InlineNameChoices = GetSharedNameChoices();
                    node.InlineNameValue = export.FileRef.GetNameEntry(nameIndex);
                    node.InlineNameIndexValue = nameNumber.ToString();
                    break;
            }

            node.IsInlineEditing = true;
        }

        private string GetInlineObjectDisplayText(int objectIndex)
        {
            if (CurrentLoadedExport?.FileRef is not { } package)
            {
                return "None";
            }
            return objectIndex == 0 ? "None" : package.GetEntryString(objectIndex);
        }

        private void InlineObjectIndex_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: BinInterpNode node } && int.TryParse(node.InlineObjectIndexValue, out int objectIndex))
            {
                node.InlineObjectDisplayValue = node.MaterialTexture is { } matTex
                    ? (objectIndex == 0 ? "None" : matTex.Material.FileRef.GetEntryString(objectIndex))
                    : GetInlineObjectDisplayText(objectIndex);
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
            if (PendingInlineEditorPath is null
                || sender is not FrameworkElement { DataContext: BinInterpNode node } editor
                || editor.Name != PendingInlineEditorName
                || GetTreePath(node) != PendingInlineEditorPath)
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
            if (node is null || CurrentLoadedExport is not { } export)
            {
                return false;
            }

            if (node.MaterialTexture is { } textureReference)
            {
                var matPackage = textureReference.Material?.FileRef;
                if (matPackage is null
                    || !int.TryParse(objectIndexValue ?? scalarValue, out int textureIndex)
                    || textureIndex != 0 && matPackage.GetEntry(textureIndex)?.IsA("Texture") != true)
                    return ShowInvalidInlineValue("Enter 0 or a texture entry index from this package.");

                if (textureReference.ReadIndex() != textureIndex)
                {
                    try
                    {
                        textureReference.WriteIndex(textureIndex);
                    }
                    catch (Exception ex)
                    {
                        return ShowInvalidInlineValue(ex.Message);
                    }
                    node.UIndexValue = textureIndex;
                    LoadExport(export);
                    MaterialTextureChanged?.Invoke(this, EventArgs.Empty);
                }
                return true;
            }

            int offset = node.Offset;
            if (offset < 0)
            {
                return false;
            }

            byte[] data = export.Data;
            var endian = export.FileRef.Endian;

            switch (node.Tag)
            {
                case NodeType.ArrayLeafInt:
                case NodeType.StructLeafInt:
                    if (offset > data.Length - sizeof(int))
                        return ShowInvalidInlineValue("Offset is out of range of the export data.");
                    if (!int.TryParse(scalarValue, out int intValue))
                    {
                        return ShowInvalidInlineValue("Enter a valid 32-bit integer.");
                    }
                    data.OverwriteRange(offset, EndianBitConverter.GetBytes(intValue, endian));
                    break;
                case NodeType.ArrayLeafFloat:
                case NodeType.StructLeafFloat:
                    if (offset > data.Length - sizeof(float))
                        return ShowInvalidInlineValue("Offset is out of range of the export data.");
                    if (!float.TryParse(scalarValue, out float floatValue))
                    {
                        return ShowInvalidInlineValue("Enter a valid floating-point value.");
                    }
                    data.OverwriteRange(offset, EndianBitConverter.GetBytes(BitConverter.SingleToInt32Bits(floatValue), endian));
                    break;
                case NodeType.ArrayLeafBool:
                    if (offset >= data.Length)
                        return ShowInvalidInlineValue("Offset is out of range of the export data.");
                    if (!bool.TryParse(scalarValue, out bool arrayBoolValue))
                    {
                        return ShowInvalidInlineValue("Enter True or False.");
                    }
                    data[offset] = arrayBoolValue ? (byte)1 : (byte)0;
                    break;
                case NodeType.StructLeafBool:
                    if (offset > data.Length - sizeof(int))
                        return ShowInvalidInlineValue("Offset is out of range of the export data.");
                    if (!bool.TryParse(scalarValue, out bool boolValue))
                    {
                        return ShowInvalidInlineValue("Enter True or False.");
                    }
                    data.OverwriteRange(offset, EndianBitConverter.GetBytes(boolValue ? 1 : 0, endian));
                    break;
                case NodeType.ArrayLeafByte:
                case NodeType.StructLeafByte:
                    if (offset >= data.Length)
                        return ShowInvalidInlineValue("Offset is out of range of the export data.");
                    if (!byte.TryParse(scalarValue, out byte byteValue))
                    {
                        return ShowInvalidInlineValue("Enter an integer from 0 through 255.");
                    }
                    data[offset] = byteValue;
                    break;
                case NodeType.ArrayLeafObject:
                case NodeType.StructLeafObject:
                    if (offset > data.Length - sizeof(int))
                        return ShowInvalidInlineValue("Offset is out of range of the export data.");
                    string objectValue = objectIndexValue ?? scalarValue;
                    if (!int.TryParse(objectValue, out int objectIndex) || objectIndex != 0 && !export.FileRef.IsEntry(objectIndex))
                    {
                        return ShowInvalidInlineValue("Enter 0 or a valid entry index from this package.");
                    }
                    data.OverwriteRange(offset, EndianBitConverter.GetBytes(objectIndex, endian));
                    node.UIndexValue = objectIndex;
                    break;
                case NodeType.ArrayLeafName:
                case NodeType.ArrayLeafEnum:
                case NodeType.StructLeafName:
                case NodeType.StructLeafEnum:
                    if (offset > data.Length - 8)
                        return ShowInvalidInlineValue("Offset is out of range of the export data.");
                    if (!int.TryParse(nameNumberValue, out int nameNumber) || nameNumber < 0)
                    {
                        return ShowInvalidInlineValue("Select a valid package name and enter a non-negative instance number.");
                    }
                    if (!TryResolveInlineName(nameValue, out int nameIndex))
                    {
                        return false;
                    }
                    data.OverwriteRange(offset, EndianBitConverter.GetBytes(nameIndex, endian));
                    data.OverwriteRange(offset + 4, EndianBitConverter.GetBytes(nameNumber, endian));
                    break;
                case NodeType.Guid:
                    if (offset > data.Length - 16)
                        return ShowInvalidInlineValue("Offset is out of range of the export data.");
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

            export.Data = data;
            return true;
        }

        private bool TryResolveInlineName(string name, out int nameIndex)
        {
            if (CurrentLoadedExport?.FileRef is not { } package || string.IsNullOrWhiteSpace(name))
            {
                nameIndex = -1;
                ShowInvalidInlineValue("Select a valid package name and enter a non-negative instance number.");
                return false;
            }

            nameIndex = package.findName(name);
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

            nameIndex = package.FindNameOrAdd(result);
            InlineNameChoices = null;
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

        private (BinInterpNode Root, bool IsGenericScan) PerformScanBackground(
            ExportEntry scannedExport,
            BinInterpNode topLevelTree,
            int binarystart,
            InterpreterMode scanMode,
            int scanByteShift)
        {
            if (scannedExport == null) return (topLevelTree, false); //Could happen due to multithread
            bool isGenericScan = false;
            try
            {
                var subNodes = new List<ITreeItem>();
                topLevelTree.Items = subNodes;
                var pcc = scannedExport.FileRef;

                int netIndexOffset = 0;
                if (scannedExport.HasStack)
                {
                    subNodes.AddRange(StartStackScan(out netIndexOffset));
                }

                //pre-property binary
                if (!scannedExport.IsDefaultObject)
                {
                    switch (scannedExport.ClassName)
                    {
                        case "DominantSpotLightComponent":
                        case "DominantDirectionalLightComponent":
                            subNodes.AddRange(StartDominantLightScan());
                            break;
                    }
                }

                var dataReadOnly = scannedExport.DataReadOnly;
                if (scannedExport.TemplateOwnerClassIdx is var toci and >= 0 && toci <= dataReadOnly.Length - sizeof(int))
                {
                    int n = EndianReader.ToInt32(dataReadOnly[toci..], pcc.Endian);
                    subNodes.Add(new BinInterpNode(toci, $"TemplateOwnerClass: #{n} {pcc.GetEntryString(n)}", NodeType.StructLeafObject) { Length = 4 });
                    IEntry parent = scannedExport.Parent;
                    while (parent is not null)
                    {
                        if (parent is ExportEntry { IsDefaultObject: true } && toci <= dataReadOnly.Length - 12)
                        {
                            string templateNameString = pcc.GetNameEntry(EndianReader.ToInt32(dataReadOnly[(toci + 4)..], pcc.Endian));
                            var templateName = new NameReference(templateNameString, EndianReader.ToInt32(dataReadOnly[(toci + 8)..], pcc.Endian));
                            subNodes.Add(new BinInterpNode(toci + 4, $"TemplateName: {templateName.Instanced}", NodeType.StructLeafName) { Length = 8 });
                            break;
                        }
                        parent = parent.Parent;
                    }
                }
                else if (netIndexOffset >= 0 && netIndexOffset <= dataReadOnly.Length - sizeof(int))
                {
                    int netIndex = EndianReader.ToInt32(dataReadOnly[netIndexOffset..], pcc.Endian);
                    subNodes.Add(new BinInterpNode(netIndexOffset, $"NetIndex: {netIndex}", NodeType.StructLeafInt) { Length = 4 });
                }

                if (!scannedExport.IsDefaultObject)
                {
                    string className = scannedExport.ClassName;
                    switch (className)
                    {
                        case "ShaderCache":
                            subNodes.AddRange(StartShaderCacheScanStream(ref binarystart));
                            WireParentLinks(topLevelTree);
                            return (topLevelTree, false);
                        case "ShaderCachePayload": //Consoles
                            subNodes.AddRange(StartShaderCachePayloadScanStream(ref binarystart));
                            WireParentLinks(topLevelTree);
                            return (topLevelTree, false);
                    }
                    if (scannedExport.IsA("BioPawn"))
                    {
                        className = "BioPawn";
                    }
                    var data = scannedExport.Data;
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
                            if (scannedExport.Game.IsGame1()) // Only game 1 has binary data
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
                            var wwiseStreamIdMap = BuildWwiseStreamIdMap(pcc);
                            subNodes.AddRange(new WwiseBankScans(wwiseStreamIdMap).Scan_WwiseBank(data, scannedExport));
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
                            if (!scannedExport.HasStack)
                            {
                                isGenericScan = true;
                                subNodes.AddRange(StartGenericScan(data, ref binarystart, scanMode, scanByteShift));
                            }

                            break;
                    }
                }
                topLevelTree.RemoveNullNodes();
                WireParentLinks(topLevelTree);
            }
            catch (Exception ex)
            {
                topLevelTree.Items.Add(new BinInterpNode(ex.FlattenException()));
            }
            return (topLevelTree, isGenericScan);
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
            
            if (closestOffset.Items is null || closestOffset.Items.Count == 0) // Handle offset being inside a leaf node with no children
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
            PreviousLoadedFileRef = null;
            PreviousLoadedUIndex = -1;
            PreviousSelectedTreePath = null;
            PreviousExpandedTreePaths.Clear();
            ClearPendingInlineEditorRestore();
            //Todo: convert to this single byteprovider and clear bytes rather than instantiating new ones.
            if (BinaryInterpreter_Hexbox is not null)
            {
                BinaryInterpreter_Hexbox.ByteProvider = new ReadOptimizedByteProvider();
            }
            TreeViewItems.ClearEx();
            WwiseStreamFilterText = null;
            WwiseStreamFilterVisibility = Visibility.Collapsed;
            SelectedFileOffset = null;
            if (CurrentLoadedExport != null && CurrentLoadedExport.DataSize > 20480)
            {
                //There was likely a large amount of nodes placed onto the UI
                //Lets free that memory once this export unloads
                //but we wait a few seconds to let the UI release everything
                //(Waiting for a render does not seem to release references)
                ScheduleDeferredLargeExportGc();
            }
            CurrentLoadedExport = null;
            NotifySelectedTextureReferenceChanged(null);
        }

        private void ScheduleDeferredLargeExportGc()
        {
            if (_deferredGcTimer is null)
            {
                _deferredGcTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
                _deferredGcTimer.Tick += DeferredGcTimer_Tick;
            }
            _deferredGcTimer.Stop();
            _deferredGcTimer.Start();
        }

        private void DeferredGcTimer_Tick(object sender, EventArgs e)
        {
            _deferredGcTimer?.Stop();
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect();
        }

        private void BinaryInterpreter_SaveHexChanges_Click(object sender, RoutedEventArgs e)
        {
            if (CurrentLoadedExport is not null && BinaryInterpreter_Hexbox?.ByteProvider is ReadOptimizedByteProvider provider)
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
            BinaryInterpreter_Hexbox?.UnhighlightAll();
            var SupportedEditorSetElements = new List<FrameworkElement>();
            bool showSetButton = false;
            if (CurrentLoadedExport is { } export)
            {
                var data = export.DataReadOnly;
                var endian = export.FileRef.Endian;
                switch (BinaryInterpreter_TreeView.SelectedItem)
                {
                    case BinInterpNode bitve:
                        PreviousSelectedTreePath = GetTreePath(bitve) ?? PreviousSelectedTreePath;
                        int dataOffset = bitve.Offset;
                        if (dataOffset >= 0 && BinaryInterpreter_Hexbox is not null)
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
                                if (dataOffset >= 0 && dataOffset <= data.Length - sizeof(int))
                                {
                                    int objIdx = EndianReader.ToInt32(data, dataOffset, endian);
                                    Value_TextBox.Text = objIdx.ToString();
                                    ParsedValue_TextBlock.Text = GetInlineObjectDisplayText(objIdx);
                                    SupportedEditorSetElements.Add(Value_TextBox);
                                    SupportedEditorSetElements.Add(ParsedValue_TextBlock);
                                    showSetButton = true;
                                }
                                break;
                            case NodeType.StructLeafName:
                                if (dataOffset >= 0 && dataOffset <= data.Length - 8)
                                {
                                    TextSearch.SetTextPath(Value_ComboBox, "Name");
                                    Value_ComboBox.IsEditable = true;
                                    Value_ComboBox.ItemsSource = GetSharedNameChoices();

                                    int nameIdx = EndianReader.ToInt32(data, dataOffset, endian);
                                    int nameValueIndex = EndianReader.ToInt32(data, dataOffset + 4, endian);
                                    if (export.FileRef.IsName(nameIdx))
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
                                    showSetButton = true;
                                }
                                break;
                            case NodeType.StructLeafInt:
                                //Todo: We can add different nodeTypes to trigger different ParsedValue parsers, 
                                //such as IntOffset. Enter in int, parse as hex
                                if (dataOffset >= 0 && dataOffset <= data.Length - sizeof(int))
                                {
                                    Value_TextBox.Text = EndianReader.ToInt32(data, dataOffset, endian).ToString();
                                    SupportedEditorSetElements.Add(Value_TextBox);
                                    showSetButton = true;
                                }
                                break;
                            case NodeType.StructLeafFloat:
                                if (dataOffset >= 0 && dataOffset <= data.Length - sizeof(float))
                                {
                                    Value_TextBox.Text = EndianReader.ToSingle(data, dataOffset, endian).ToString();
                                    SupportedEditorSetElements.Add(Value_TextBox);
                                    showSetButton = true;
                                }
                                break;
                            case NodeType.Guid:
                                if (dataOffset >= 0 && dataOffset <= data.Length - 16)
                                {
                                    Value_TextBox.Text = EndianReader.ToGuid(data.Slice(dataOffset, 16), endian).ToString();
                                    SupportedEditorSetElements.Add(Value_TextBox);
                                    showSetButton = true;
                                }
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
                        if (uptve.Property != null && BinaryInterpreter_Hexbox is not null)
                        {
                            var hexPos = uptve.Property.ValueOffset;
                            BinaryInterpreter_Hexbox.SelectionStart = hexPos;
                            BinaryInterpreter_Hexbox.SelectionLength = 1; //maybe change
                            bool highlighted = false;
                            switch (uptve.Property)
                            {
                                case ObjectProperty:
                                case FloatProperty:
                                case IntProperty:
                                    if (uptve.UPParent?.Property is StructProperty { IsImmutable: true }
                                        or ArrayProperty<IntProperty> or ArrayProperty<FloatProperty> or ArrayProperty<ObjectProperty>)
                                    {
                                        BinaryInterpreter_Hexbox.Highlight(uptve.Property.ValueOffset, 4);
                                        highlighted = true;
                                    }
                                    break;
                                case NameProperty _:
                                    if (uptve.UPParent?.Property is StructProperty { IsImmutable: true }
                                        or ArrayProperty<NameProperty>)
                                    {
                                        BinaryInterpreter_Hexbox.Highlight(uptve.Property.ValueOffset, 8);
                                        highlighted = true;
                                    }
                                    break;
                            }

                            if (!highlighted)
                            {
                                BinaryInterpreter_Hexbox.Highlight(uptve.Property.StartOffset, uptve.Property.GetLength(export.FileRef));
                            }
                        }
                        break;
                }
            }

            //Hide the non-used controls
            foreach (FrameworkElement fe in EditorSetElements)
            {
                fe.Visibility = SupportedEditorSetElements.Contains(fe) ? Visibility.Visible : Visibility.Collapsed;
            }
            EditorSet_Separator.Visibility = SupportedEditorSetElements.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            Set_Button.Visibility = showSetButton ? Visibility.Visible : Visibility.Collapsed;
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
            if (BinaryInterpreter_Hexbox is null)
            {
                return;
            }
            if (!_isLoadedInitialized)
            {
                _isLoadedInitialized = true;
                this.bind(HexBoxMinWidthProperty, BinaryInterpreter_Hexbox, nameof(BinaryInterpreter_Hexbox.MinimumContentWidth));
                this.bind(HexBoxMaxWidthProperty, BinaryInterpreter_Hexbox, nameof(BinaryInterpreter_Hexbox.MaximumContentWidth));
            }

            BinaryInterpreter_Hexbox.InsertActiveChanged -= BinaryInterpreter_Hexbox_InsertActiveChanged;
            BinaryInterpreter_Hexbox.InsertActiveChanged += BinaryInterpreter_Hexbox_InsertActiveChanged;
        }

        private void BinaryInterpreter_Hexbox_InsertActiveChanged(object sender, EventArgs e)
        {
            if (BinaryInterpreter_Hexbox is not null)
            {
                ToggleInsertMode_Button.IsChecked = BinaryInterpreter_Hexbox.InsertActive;
            }
        }

        private void ToggleInsertMode_Click(object sender, RoutedEventArgs e)
        {
            if (BinaryInterpreter_Hexbox is not null)
            {
                BinaryInterpreter_Hexbox.InsertActive = ToggleInsertMode_Button.IsChecked == true;
            }
        }

        private void hb1_SelectionChanged(object sender, EventArgs e)
        {
            if (BinaryInterpreter_Hexbox?.ByteProvider is not ReadOptimizedByteProvider provider || CurrentLoadedExport is not { } export)
            {
                StatusBar_LeftMostText.Text = "Nothing Selected";
                SelectedFileOffset = null;
                return;
            }

            int start = (int)BinaryInterpreter_Hexbox.SelectionStart;
            int len = (int)BinaryInterpreter_Hexbox.SelectionLength;
            var currentData = provider.Span;
            int size = currentData.Length;
            try
            {
                if (!currentData.IsEmpty && start >= 0 && start < size)
                {
                    var pcc = export.FileRef;
                    var endian = pcc.Endian;
                    string s = $"Byte: {currentData[start]}"; //if selection is same as size this will crash.
                    if (start <= currentData.Length - 2)
                    {
                        ushort val = EndianReader.ToUInt16(currentData, start, endian);
                        s += $", UShort: {val}";
                    }
                    if (start <= currentData.Length - 4)
                    {
                        int val = EndianReader.ToInt32(currentData, start, endian);
                        s += $", Int: {val}";
                        float fval = EndianReader.ToSingle(currentData, start, endian);
                        s += $", Float: {fval}";
                        if (pcc.IsName(val))
                        {
                            s += $", Name: {pcc.GetNameEntry(val)}";
                        }
                        var entry = pcc.GetEntry(val);
                        if (entry is ExportEntry exp)
                        {
                            s += $", Export: {exp.ObjectName.Instanced}";
                        }
                        else if (entry is ImportEntry imp)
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
                    SelectedFileOffset = $"{(long)export.DataOffset + start:X8}";
                }
                else
                {
                    StatusBar_LeftMostText.Text = "Nothing Selected";
                    SelectedFileOffset = null;
                }
            }
            catch
            {
                // ignored
            }
        }

        private void viewModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (GenericParsing_ComboBox.SelectedItem is not InterpreterMode mode)
            {
                return;
            }
            interpreterMode = mode;
            if (!LoadingNewData && CurrentLoadedExport is not null && LoadedContent_Panel.Visibility == Visibility.Visible)
            {
                StartBinaryScan();
            }
        }

        private void ParseBinary_Button_Click(object sender, RoutedEventArgs e)
        {
            StartBinaryScan();
        }

        private void ByteShift_UpDown_ValueChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            if (!LoadingNewData && CurrentLoadedExport is not null && LoadedContent_Panel.Visibility == Visibility.Visible)
            {
                StartBinaryScan();
            }
        }

        private void SetValue_Click(object sender, RoutedEventArgs e)
        {
            switch (BinaryInterpreter_TreeView.SelectedItem)
            {
                case BinInterpNode bitve:
                    string comboName = Value_ComboBox.SelectedItem is IndexedName selectedName && Value_ComboBox.Text == selectedName.ToString()
                        ? selectedName.Name
                        : Value_ComboBox.Text;
                    TryWriteNodeValue(bitve, Value_TextBox.Text, Value_TextBox.Text, comboName, NameIndex_TextBox.Text);
                    break;
                case UPropertyTreeViewEntry uptve:
                    if (uptve.Property != null)
                    {
                        var hexPos = uptve.Property.ValueOffset;
                    }
                    break;
            }
        }

        private void RemoveArrayElement_Button_Click(object sender, RoutedEventArgs e)
        {
        }

        private void AddArrayElement_Button_Click(object sender, RoutedEventArgs e)
        {
            if (CurrentLoadedExport is not { } export || BinaryInterpreter_TreeView.SelectedItem is not BinInterpNode bitvi)
            {
                return;
            }

            switch (bitvi.ArrayAddAlgorithm)
            {
                case BinInterpNode.ArrayPropertyChildAddAlgorithm.FourBytes:
                    BinInterpNode container = bitvi;
                    if (container.Tag == NodeType.ArrayLeafObject)
                    {
                        container = bitvi.Parent as BinInterpNode;
                    }
                    if (container is null)
                    {
                        return;
                    }

                    int numberToAdd = Math.Max(1, AddArrayCount ?? 1);
                    var dataCopy = export.Data;
                    var endian = export.FileRef.Endian;
                    int countOffset = container.Offset;
                    if (countOffset < 0 || countOffset > dataCopy.Length - sizeof(int))
                    {
                        return;
                    }

                    int count = EndianReader.ToInt32(dataCopy, countOffset, endian);
                    long insertOffset = countOffset + ((long)count + 1) * sizeof(int);
                    long bytesToInsert = (long)numberToAdd * sizeof(int);
                    if (count < 0 || insertOffset < 0 || insertOffset > dataCopy.Length || bytesToInsert <= 0 || dataCopy.Length + bytesToInsert > int.MaxValue)
                    {
                        return;
                    }

                    // Increment count
                    dataCopy.OverwriteRange(countOffset, EndianBitConverter.GetBytes(count + numberToAdd, endian));

                    // Insert zeroed bytes at end of array
                    byte[] newData = new byte[dataCopy.Length + (int)bytesToInsert];
                    int split = (int)insertOffset;
                    Buffer.BlockCopy(dataCopy, 0, newData, 0, split);
                    Buffer.BlockCopy(dataCopy, split, newData, split + (int)bytesToInsert, dataCopy.Length - split);
                    export.Data = newData;
                    break;
            }
        }

        private void Value_TextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (ParsedValue_TextBlock.Visibility == Visibility.Visible && int.TryParse(Value_TextBox.Text, out int objectIndex))
            {
                ParsedValue_TextBlock.Text = GetInlineObjectDisplayText(objectIndex);
            }
        }

        private void ValueTextBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && Set_Button.Visibility == Visibility.Visible)
            {
                SetValue_Click(sender, e);
                e.Handled = true;
            }
        }

        public override void Dispose()
        {
            binaryScanVersion++;
            isBinaryScanRunning = false;
            pendingReferenceIssue = null;
            if (_deferredGcTimer is not null)
            {
                _deferredGcTimer.Stop();
                _deferredGcTimer.Tick -= DeferredGcTimer_Tick;
                _deferredGcTimer = null;
            }
            if (BinaryInterpreter_Hexbox is not null)
            {
                BinaryInterpreter_Hexbox.InsertActiveChanged -= BinaryInterpreter_Hexbox_InsertActiveChanged;
                BinaryInterpreter_Hexbox.ByteProvider = null;
                BinaryInterpreter_Hexbox = null;
            }
            TreeViewItems.Clear();
            PreviousExpandedTreePaths.Clear();
            PreviousSelectedTreePath = null;
            PreviousLoadedFileRef = null;
            PreviousLoadedUIndex = -1;
            ParentNameList = null;
            InlineNameChoices = null;
            CurrentLoadedExport = null;
            DispatcherHelper.EmptyQueue(); //this should force out references to us hopefully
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
