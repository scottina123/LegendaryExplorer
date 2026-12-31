using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LegendaryExplorer.Dialogs;
using LegendaryExplorer.Misc;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.SharedUI.Controls;
using LegendaryExplorer.Tools.PackageEditor;
using LegendaryExplorerCore.Gammtek.IO;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Kismet;
using LegendaryExplorerCore.Matinee;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using static LegendaryExplorerCore.Unreal.UnrealFlags;
using MessageBox = LegendaryExplorer.SharedUI.ThemedMessageBox;

namespace LegendaryExplorer.UserControls.ExportLoaderControls
{
    /// <summary>
    /// Interaction logic for MetadataEditorWPF.xaml
    /// </summary>
    public partial class EntryMetadataExportLoader : ExportLoaderControl
    {
        // This is an ExportLoaderControl as it can technically function as one. It can also function as an ImportLoader.
        private const int HEADER_OFFSET_EXP_IDXCLASS = 0x0;
        private const int HEADER_OFFSET_EXP_IDXSUPERCLASS = 0x4;
        private const int HEADER_OFFSET_EXP_IDXLINK = 0x8;
        private const int HEADER_OFFSET_EXP_IDXOBJECTNAME = 0xC;
        private const int HEADER_OFFSET_EXP_INDEXVALUE = 0x10;
        private const int HEADER_OFFSET_EXP_IDXARCHETYPE = 0x14;
        private const int HEADER_OFFSET_EXP_OBJECTFLAGS = 0x18;

        private const int HEADER_OFFSET_IMP_IDXPACKAGEFILE = 0x0;
        private const int HEADER_OFFSET_IMP_IDXCLASSNAME = 0x8;
        private const int HEADER_OFFSET_IMP_IDXLINK = 0x10;
        private const int HEADER_OFFSET_IMP_IDXOBJECTNAME = 0x14;
        private const int HEADER_OFFSET_IMP_INDEXVALUE = 0x18;

        private const int MaxObjectNameSuggestions = 50;

        private static readonly GridLength StandardRowHeight = new(24);
        private static readonly GridLength CollapsedRowHeight = new(0);

        private static readonly EObjectFlags[] AllObjectFlags = Enums.GetValues<EObjectFlags>().Distinct().ToArray();
        private static readonly EExportFlags[] AllExportFlags = Enums.GetValues<EExportFlags>().Distinct().ToArray();
        private static readonly EPackageFlags[] AllPackageFlags = Enums.GetValues<EPackageFlags>().Distinct().ToArray();

        private IEntry _currentLoadedEntry;
        public IEntry CurrentLoadedEntry
        {
            get => _currentLoadedEntry;
            private set
            {
                bool changed = SetProperty(ref _currentLoadedEntry, value);
                CurrentLoadedExport = value as ExportEntry;
                if (changed)
                {
                    OnCurrentLoadedEntryChanged();
                }
            }
        }

        private string _documentationString = "No entry loaded!";
        public string DocumentationString
        {
            get => _documentationString;
            set => SetProperty(ref _documentationString, value);
        }

        public void OnCurrentLoadedEntryChanged()
        {
            if (CurrentLoadedEntry != null)
            {
                var db = LEXDocuDB.LoadDocuDB(CurrentLoadedEntry.Game);
                DocumentationString = db?.GetDocumentation(CurrentLoadedEntry) ?? "No documentation on this class";
            }
            else
            {
                DocumentationString = "No entry selected";
            }
        }

        private byte[] OriginalHeader;

        public ObservableCollectionExtended<IndexedName> ObjectNameSuggestions { get; } = new();
        public int CurrentObjectNameIndex { get; private set; } = -1;
        private int _pendingImportClassNameIndex = -1;
        private int _pendingImportPackageFileNameIndex = -1;

        private ObservableCollectionExtended<IndexedName> _fallbackNamesList;
        private IMEPackage _fallbackNamesPackage;

        private bool _isObjectNameSuggestionsOpen;
        public bool IsObjectNameSuggestionsOpen
        {
            get => _isObjectNameSuggestionsOpen;
            set => SetProperty(ref _isObjectNameSuggestionsOpen, value);
        }

        private ReadOptimizedByteProvider headerByteProvider;
        private bool loadingNewData;
        private bool? _isShowingExportLayout;
        private bool _isShowingPackageFlags = true;
        private Window _hostWindow;
        private bool _isDisposed;

        private bool _objectNameSaveButtonClickInProgress;
        private bool _objectNameSuggestionClickInProgress;
        private bool _objectIndexSaveButtonClickInProgress;
        private bool _classSaveButtonClickInProgress;
        private bool _superclassSaveButtonClickInProgress;
        private bool _packageLinkSaveButtonClickInProgress;
        private bool _archetypeSaveButtonClickInProgress;

        public bool SubstituteImageForHexBox
        {
            get => (bool)GetValue(SubstituteImageForHexBoxProperty);
            set => SetValue(SubstituteImageForHexBoxProperty, value);
        }

        public static readonly DependencyProperty SubstituteImageForHexBoxProperty = DependencyProperty.Register(
            nameof(SubstituteImageForHexBox), typeof(bool), typeof(EntryMetadataExportLoader), new PropertyMetadata(false, SubstituteImageForHexBoxChangedCallback));

        private static void SubstituteImageForHexBoxChangedCallback(DependencyObject obj, DependencyPropertyChangedEventArgs e)
        {
            // The hex box is native WPF, so busy overlays draw over it directly. Nothing to substitute.
        }

        public string ObjectIndexOffsetText => CurrentLoadedEntry is ImportEntry ? "0x18 Object index:" : "0x10 Object index:";

        public EntryMetadataExportLoader() : base("Metadata Editor")
        {
            LoadCommands();
            InitializeComponent();
        }

        private bool ControlLoaded;

        private bool _hexChanged;
        private int _exportFlagsOffset;
        private int _packageFlagsOffset = -1;

        public bool HexChanged
        {
            get => _hexChanged && CurrentLoadedEntry != null;
            private set
            {
                if (SetProperty(ref _hexChanged, value))
                {
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        public ICommand SaveHexChangesCommand { get; private set; }

        private void LoadCommands()
        {
            SaveHexChangesCommand = new GenericCommand(SaveHexChanges, CanSaveHexChanges);
        }

        private bool CanSaveHexChanges() => CurrentLoadedEntry != null && HexChanged;

        private void SaveHexChanges()
        {
            if (CurrentLoadedEntry == null || headerByteProvider == null)
            {
                return;
            }

            ReadOnlySpan<byte> bytes = GetHeaderBytes();
            if (!TryValidatePendingHeader(CurrentLoadedEntry, bytes, out string validationError))
            {
                MessageBox.Show(validationError);
                return;
            }

            var packageEditorWindow = FindAncestor<PackageEditorWindow>(this);
            TabControl activeTabControl = packageEditorWindow?.FindName("EditorTabs") as TabControl ?? FindAncestor<TabControl>(this);
            int? selectedTabIndex = activeTabControl?.SelectedIndex;
            IEntry savedEntry = CurrentLoadedEntry;

            ExportEntry oldParent = CurrentLoadedEntry is ExportEntry currentExport
                ? currentExport.Parent as ExportEntry
                : null;

            try
            {
                CurrentLoadedEntry.SetHeaderValuesFromByteArray(bytes.ToArray());
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to save header changes:\n\n{ex.Message}");
                return;
            }

            switch (CurrentLoadedEntry)
            {
                case ExportEntry exportEntry:
                    if (oldParent != exportEntry.Parent)
                    {
                        if (exportEntry.idxLink < 0)
                        {
                            // Moving an export under an ImportEntry parent: detach from old export parent's
                            // sequence/interp/collection lists without letting MoveConnectedSequenceObjects overwrite idxLink to 0.
                            if (oldParent != null)
                            {
                                KismetHelper.SynchronizeSequenceObjectMembership(exportEntry, oldParent, null);
                                MatineeHelper.RemoveFromParentInterpList(exportEntry, oldParent);
                                StaticCollectionActor.SynchronizeCollectionMembership(exportEntry, oldParent, null);
                            }
                        }
                        else
                        {
                            ExportEntry newParent = exportEntry.Parent as ExportEntry;
                            foreach (ExportEntry movedExport in KismetHelper.MoveConnectedSequenceObjects(exportEntry, oldParent, newParent))
                            {
                                MatineeHelper.RemoveFromParentInterpList(movedExport, oldParent);
                                MatineeHelper.AddToParentInterpList(movedExport);
                                StaticCollectionActor.SynchronizeCollectionMembership(movedExport, oldParent, newParent);
                            }
                        }
                    }

                    LoadExport(exportEntry);
                    break;
                case ImportEntry importEntry:
                    LoadImport(importEntry);
                    break;
            }

            if (activeTabControl != null && selectedTabIndex is int selectedIndex && selectedIndex >= 0)
            {
                activeTabControl.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
                {
                    if (!_isDisposed
                        && ReferenceEquals(CurrentLoadedEntry, savedEntry)
                        && selectedIndex < activeTabControl.Items.Count
                        && activeTabControl.Items[selectedIndex] is TabItem tab
                        && tab.IsEnabled
                        && tab.Visibility == Visibility.Visible)
                    {
                        activeTabControl.SelectedIndex = selectedIndex;
                    }
                }));
            }
        }

        private static bool TryValidatePendingHeader(IEntry entry, ReadOnlySpan<byte> bytes, out string error)
        {
            error = null;
            IMEPackage pcc = entry.FileRef;
            if (pcc == null)
            {
                error = "The loaded entry has no associated package.";
                return false;
            }

            if (entry is ImportEntry)
            {
                if (bytes.Length != ImportEntry.HeaderLength)
                {
                    error = $"Import header must be exactly {ImportEntry.HeaderLength} bytes (currently {bytes.Length} bytes).";
                    return false;
                }

                int idxPackageFile = EndianReader.ToInt32(bytes, HEADER_OFFSET_IMP_IDXPACKAGEFILE, pcc.Endian);
                int idxClassName = EndianReader.ToInt32(bytes, HEADER_OFFSET_IMP_IDXCLASSNAME, pcc.Endian);
                int idxLink = EndianReader.ToInt32(bytes, HEADER_OFFSET_IMP_IDXLINK, pcc.Endian);
                int idxObjectName = EndianReader.ToInt32(bytes, HEADER_OFFSET_IMP_IDXOBJECTNAME, pcc.Endian);

                if (!pcc.IsName(idxPackageFile))
                {
                    error = $"Package file name index {idxPackageFile} is out of range for this package's name table.";
                    return false;
                }

                int noneNameIndex = pcc.findName("None");
                if (noneNameIndex >= 0 && idxPackageFile == noneNameIndex)
                {
                    error = "Cannot set Package File to 'None', this is not allowed by the game engine.";
                    return false;
                }

                if (!pcc.IsName(idxClassName))
                {
                    error = $"Class name index {idxClassName} is out of range for this package's name table.";
                    return false;
                }

                if (!pcc.IsName(idxObjectName))
                {
                    error = $"Object name index {idxObjectName} is out of range for this package's name table.";
                    return false;
                }

                if (WouldCreateLinkCycle(entry, idxLink))
                {
                    error = "Cannot link to self or a descendant, this would create an infinite parent cycle.";
                    return false;
                }

                return true;
            }

            if (entry is ExportEntry exportEntry)
            {
                if (!TryGetExportDynamicOffsets(exportEntry, bytes, out _, out _, out int packageGuidOffset, out int packageFlagsOffset))
                {
                    error = "Export header length or internal counts (ComponentMap / GenerationNetObjectCount) are invalid.";
                    return false;
                }

                int expectedLength = packageFlagsOffset >= 0 ? packageFlagsOffset + 4 : packageGuidOffset + 16;
                if (bytes.Length != expectedLength)
                {
                    error = $"Export header must be exactly {expectedLength} bytes for its current counts (currently {bytes.Length} bytes).";
                    return false;
                }

                int idxClass = EndianReader.ToInt32(bytes, HEADER_OFFSET_EXP_IDXCLASS, pcc.Endian);
                int idxSuperClass = EndianReader.ToInt32(bytes, HEADER_OFFSET_EXP_IDXSUPERCLASS, pcc.Endian);
                int idxLink = EndianReader.ToInt32(bytes, HEADER_OFFSET_EXP_IDXLINK, pcc.Endian);
                int idxObjectName = EndianReader.ToInt32(bytes, HEADER_OFFSET_EXP_IDXOBJECTNAME, pcc.Endian);

                if (!pcc.IsName(idxObjectName))
                {
                    error = $"Object name index {idxObjectName} is out of range for this package's name table.";
                    return false;
                }

                if (idxClass == exportEntry.UIndex)
                {
                    error = "Cannot set class to self, this will cause infinite recursion in game.";
                    return false;
                }

                if (WouldCreateSuperclassCycle(exportEntry, idxSuperClass))
                {
                    error = "Cannot set superclass to self or a subclass, this will cause infinite recursion in game.";
                    return false;
                }

                if (WouldCreateLinkCycle(exportEntry, idxLink))
                {
                    error = "Cannot link to self or a descendant, this would create an infinite parent cycle.";
                    return false;
                }

                return true;
            }

            return true;
        }

        private static bool TryGetExportDynamicOffsets(
            ExportEntry exportEntry,
            ReadOnlySpan<byte> header,
            out int exportFlagsOffset,
            out int generationNetObjectCount,
            out int packageGuidOffset,
            out int packageFlagsOffset)
        {
            exportFlagsOffset = 40;
            generationNetObjectCount = 0;
            packageGuidOffset = -1;
            packageFlagsOffset = -1;

            if (exportEntry?.FileRef == null || header.Length < 40)
            {
                return false;
            }

            Endian endian = exportEntry.FileRef.Endian;
            if (exportEntry.HasComponentMap)
            {
                if (header.Length < 44)
                {
                    return false;
                }

                int componentCount = EndianReader.ToInt32(header, 40, endian);
                if (componentCount < 0 || (long)componentCount * 12 > header.Length - 44)
                {
                    return false;
                }

                exportFlagsOffset = 44 + componentCount * 12;
            }

            if (exportFlagsOffset + 8 > header.Length)
            {
                return false;
            }

            int genCount = EndianReader.ToInt32(header, exportFlagsOffset + 4, endian);
            if (genCount < 0 || (long)genCount * 4 > header.Length - (exportFlagsOffset + 8))
            {
                return false;
            }

            generationNetObjectCount = genCount;
            packageGuidOffset = exportFlagsOffset + 8 + genCount * 4;
            if (packageGuidOffset + 16 > header.Length)
            {
                return false;
            }

            bool hasPackageFlags = !(exportEntry.FileRef.Platform is MEPackage.GamePlatform.Xenon && exportEntry.FileRef.Game is MEGame.ME1);
            if (hasPackageFlags)
            {
                if (packageGuidOffset + 20 > header.Length)
                {
                    return false;
                }

                packageFlagsOffset = packageGuidOffset + 16;
            }

            return true;
        }

        internal static bool WouldCreateLinkCycle(IEntry entry, int newLinkUIndex)
        {
            if (entry == null || newLinkUIndex == 0)
            {
                return false;
            }

            if (newLinkUIndex == entry.UIndex)
            {
                return true;
            }

            IMEPackage pcc = entry.FileRef;
            if (pcc == null)
            {
                return false;
            }

            int maxSteps = pcc.ImportCount + pcc.ExportCount + 1;
            int current = newLinkUIndex;
            int steps = 0;
            while (current != 0 && steps++ < maxSteps)
            {
                if (current == entry.UIndex)
                {
                    return true;
                }

                if (!pcc.TryGetEntry(current, out IEntry ancestor))
                {
                    break;
                }

                current = ancestor.idxLink;
            }

            return false;
        }

        private static bool WouldCreateSuperclassCycle(ExportEntry exportEntry, int newSuperclassUIndex)
        {
            if (exportEntry == null || newSuperclassUIndex == 0)
            {
                return false;
            }

            if (newSuperclassUIndex == exportEntry.UIndex)
            {
                return true;
            }

            IMEPackage pcc = exportEntry.FileRef;
            if (pcc == null)
            {
                return false;
            }

            int maxSteps = pcc.ExportCount + 1;
            int current = newSuperclassUIndex;
            int steps = 0;
            while (current != 0 && steps++ < maxSteps)
            {
                if (current == exportEntry.UIndex)
                {
                    return true;
                }

                if (!pcc.TryGetUExport(current, out ExportEntry superExport))
                {
                    break;
                }

                current = superExport.idxSuperClass;
            }

            return false;
        }

        private static T FindAncestor<T>(DependencyObject dependencyObject) where T : DependencyObject
        {
            while (dependencyObject != null)
            {
                if (dependencyObject is T typedParent)
                {
                    return typedParent;
                }

                dependencyObject = VisualTreeHelper.GetParent(dependencyObject);
            }

            return null;
        }

        private void SaveHeaderChangesImmediatelyIfNeeded()
        {
            if (HexChanged)
            {
                SaveHexChanges();
            }
        }

        public override bool CanParse(ExportEntry exportEntry) => true;

        public void RefreshAllEntriesList(IMEPackage pcc)
        {
            if (pcc is null)
            {
                ClearFallbackNamesList();
                return;
            }

            if (_fallbackNamesPackage == pcc && _fallbackNamesList != null)
            {
                RebuildFallbackNamesList(pcc);
            }

            if (CurrentLoadedEntry?.FileRef == pcc && headerByteProvider != null)
            {
                UpdateAllEntryDisplayTexts();
            }
        }

        public override void PopOut()
        {
            if (CurrentLoadedEntry is ExportEntry export)
            {
                var mde = new EntryMetadataExportLoader();
                var elhw = new ExportLoaderHostedWindow(mde, export)
                {
                    Height = 620,
                    Width = 780,
                    Title = $"{export.UIndex} {export.InstancedFullPath} - {export.FileRef.FilePath}"
                };
                elhw.Show();
            }
        }

        private void ApplyEntryLayout(bool isExport, bool showPackageFlags = true)
        {
            if (_isShowingExportLayout != isExport)
            {
                GridLength exportRow = isExport ? StandardRowHeight : CollapsedRowHeight;
                GridLength importRow = isExport ? CollapsedRowHeight : StandardRowHeight;

                Row_Archetype.Height = exportRow;
                Row_ExpClass.Height = exportRow;
                Row_Superclass.Height = exportRow;
                Row_ImpClass.Height = importRow;
                Row_Packagefile.Height = importRow;
                Row_ObjectFlags.Height = exportRow;
                Row_ExportDataSize.Height = exportRow;
                Row_ExportDataOffsetDec.Height = exportRow;
                Row_ExportDataOffsetHex.Height = exportRow;
                Row_ExportExportFlags.Height = exportRow;
                Row_ExportGenerationNetObjectCount.Height = exportRow;
                Row_ExportGUID.Height = exportRow;

                InfoTab_Link_TextBlock.Text = isExport ? "0x08 Link:" : "0x10 Link:";
                InfoTab_ObjectName_TextBlock.Text = isExport ? "0x0C Object name:" : "0x14 Object name:";

                _isShowingExportLayout = isExport;
                _isShowingPackageFlags = !isExport || !showPackageFlags; // force update below
            }

            bool effectiveShowPackageFlags = isExport && showPackageFlags;
            if (_isShowingPackageFlags != effectiveShowPackageFlags)
            {
                Row_ExportPackageFlags.Height = effectiveShowPackageFlags ? StandardRowHeight : CollapsedRowHeight;
                _isShowingPackageFlags = effectiveShowPackageFlags;
            }
        }

        private void EnsureFlagItemsSourcesInitialized(bool includePackageFlags)
        {
            if (!ReferenceEquals(InfoTab_Flags_ComboBox.ItemsSource, AllObjectFlags))
            {
                InfoTab_Flags_ComboBox.ItemsSource = AllObjectFlags;
            }

            if (!ReferenceEquals(InfoTab_ExportFlags_ComboBox.ItemsSource, AllExportFlags))
            {
                InfoTab_ExportFlags_ComboBox.ItemsSource = AllExportFlags;
            }

            if (includePackageFlags)
            {
                if (!ReferenceEquals(InfoTab_PackageFlags_ComboBox.ItemsSource, AllPackageFlags))
                {
                    InfoTab_PackageFlags_ComboBox.ItemsSource = AllPackageFlags;
                }
            }
            else if (InfoTab_PackageFlags_ComboBox.ItemsSource != null)
            {
                InfoTab_PackageFlags_ComboBox.ItemsSource = null;
            }
        }

        public override void LoadExport(ExportEntry exportEntry)
        {
            if (exportEntry == null)
            {
                UnloadEntry();
                return;
            }

            bool wasSameEntry = ReferenceEquals(_currentLoadedEntry, exportEntry);
            loadingNewData = true;
            try
            {
                ResetInteractionFlags();
                IsObjectNameSuggestionsOpen = false;
                ObjectNameSuggestions.ClearEx();

                byte[] header = exportEntry.GenerateHeader();
                EnsureHeaderByteProviderInitialized();
                OriginalHeader = header;
                headerByteProvider.ReplaceBytes(header);
                CurrentLoadedEntry = exportEntry;
                if (wasSameEntry)
                {
                    OnPropertyChanged(nameof(CurrentLoadedEntry));
                    OnCurrentLoadedEntryChanged();
                }

                bool hasPackageFlags = !(exportEntry.FileRef.Platform is MEPackage.GamePlatform.Xenon && exportEntry.FileRef.Game is MEGame.ME1);
                ApplyEntryLayout(isExport: true, showPackageFlags: hasPackageFlags);

                SetDisplayedObjectNames(exportEntry.FileRef.findName(exportEntry.ObjectName.Name), exportEntry.ObjectName.Name);

                InfoTab_Headersize_TextBox.Text = $"{header.Length} bytes";
                InfoTab_ObjectnameIndex_TextBox.Text = exportEntry.indexValue.ToString();

                EnsureFlagItemsSourcesInitialized(hasPackageFlags);
                EObjectFlags objectFlags = exportEntry.ObjectFlags;
                InfoTab_Flags_ComboBox.SetSelectedItems(flag => objectFlags.Has((EObjectFlags)flag));

                InfoTab_ExportDataSize_TextBox.Text =
                    $"{exportEntry.DataSize} bytes ({FileSize.FormatSize(exportEntry.DataSize)})";
                InfoTab_ExportOffsetHex_TextBox.Text = $"0x{exportEntry.DataOffset:X8}";
                InfoTab_ExportOffsetDec_TextBox.Text = exportEntry.DataOffset.ToString();

                if (exportEntry.HasComponentMap)
                {
                    var componentMap = exportEntry.ComponentMap;
                    var sb = new StringBuilder(64 + componentMap.Count * 48);
                    sb.Append("ComponentMap: 0x28 ").Append(componentMap.Count).Append(" items\n");
                    int pairOffset = 44;
                    foreach ((NameReference name, int index) in componentMap)
                    {
                        sb.Append("0x").Append(pairOffset.ToString("X2"))
                          .Append(' ').Append(name.Instanced)
                          .Append(" => ").Append(index).Append(' ')
                          .Append(exportEntry.FileRef.GetEntryString(index + 1))
                          .Append('\n');
                        pairOffset += 12;
                    }

                    Header_Hexbox_ComponentsLabel.Text = sb.ToString();
                }
                else
                {
                    Header_Hexbox_ComponentsLabel.Text = string.Empty;
                }

                if (TryGetExportDynamicOffsets(exportEntry, header, out int exportFlagsOffset, out _, out int packageGuidOffset, out int packageFlagsOffset))
                {
                    _exportFlagsOffset = exportFlagsOffset;
                    _packageFlagsOffset = packageFlagsOffset;
                }
                else
                {
                    _exportFlagsOffset = 40;
                    packageGuidOffset = 48;
                    _packageFlagsOffset = hasPackageFlags ? 64 : -1;
                }

                InfoTab_ExportFlags_TextBlock.Text = $"0x{_exportFlagsOffset:X2} ExportFlags:";
                EExportFlags exportFlags = exportEntry.ExportFlags;
                InfoTab_ExportFlags_ComboBox.SetSelectedItems(flag => exportFlags.Has((EExportFlags)flag));

                InfoTab_GenerationNetObjectCount_TextBlock.Text = $"0x{_exportFlagsOffset + 4:X2} GenerationNetObjs:";
                int[] generationNetObjectCount = exportEntry.GenerationNetObjectCount;
                InfoTab_GenerationNetObjectCount_TextBox.Text =
                    $"{generationNetObjectCount.Length} counts: {string.Join(", ", generationNetObjectCount)}";

                InfoTab_GUID_TextBlock.Text = $"0x{packageGuidOffset:X2} Package GUID:";
                InfoTab_ExportGUID_TextBox.Text = exportEntry.PackageGUID.ToString();

                if (hasPackageFlags && _packageFlagsOffset >= 0)
                {
                    InfoTab_PackageFlags_TextBlock.Text = $"0x{_packageFlagsOffset:X2} PackageFlags:";
                    EPackageFlags packageFlags = exportEntry.PackageFlags;
                    InfoTab_PackageFlags_ComboBox.SetSelectedItems(flag => packageFlags.Has((EPackageFlags)flag));
                }
                else
                {
                    InfoTab_PackageFlags_TextBlock.Text = string.Empty;
                    InfoTab_PackageFlags_ComboBox.SetSelectedItems(null);
                }

                RestorePendingClassText();
                RestorePendingSuperclassText();
                RestorePendingLinkText();
                RestorePendingArchetypeText();
                HexChanged = false;
                Header_Hexbox?.Refresh();
                OnPropertyChanged(nameof(ObjectIndexOffsetText));
            }
            finally
            {
                loadingNewData = false;
            }
        }

        private void EnsureImportNamesSource(IMEPackage pcc)
        {
            if (pcc == null)
            {
                return;
            }

            bool impClassBound = InfoTab_ImpClass_ComboBox.ItemsSource != null && !ReferenceEquals(InfoTab_ImpClass_ComboBox.ItemsSource, _fallbackNamesList);
            bool packageFileBound = InfoTab_PackageFile_ComboBox.ItemsSource != null && !ReferenceEquals(InfoTab_PackageFile_ComboBox.ItemsSource, _fallbackNamesList);
            if (impClassBound && packageFileBound)
            {
                return;
            }

            _fallbackNamesList ??= new ObservableCollectionExtended<IndexedName>();
            if (_fallbackNamesPackage != pcc || _fallbackNamesList.Count != pcc.NameCount)
            {
                RebuildFallbackNamesList(pcc);
            }

            if (!impClassBound)
            {
                InfoTab_ImpClass_ComboBox.ItemsSource = _fallbackNamesList;
            }

            if (!packageFileBound)
            {
                InfoTab_PackageFile_ComboBox.ItemsSource = _fallbackNamesList;
            }
        }

        private void RebuildFallbackNamesList(IMEPackage pcc)
        {
            if (_fallbackNamesList == null)
            {
                return;
            }

            _fallbackNamesPackage = pcc;
            var names = new List<IndexedName>(pcc.Names.Count);
            for (int i = 0; i < pcc.Names.Count; i++)
            {
                names.Add(new IndexedName(i, pcc.Names[i]));
            }
            _fallbackNamesList.ReplaceAll(names);
        }

        private void ClearFallbackNamesList()
        {
            if (_fallbackNamesList != null)
            {
                if (ReferenceEquals(InfoTab_ImpClass_ComboBox.ItemsSource, _fallbackNamesList))
                {
                    InfoTab_ImpClass_ComboBox.ItemsSource = null;
                }
                if (ReferenceEquals(InfoTab_PackageFile_ComboBox.ItemsSource, _fallbackNamesList))
                {
                    InfoTab_PackageFile_ComboBox.ItemsSource = null;
                }
                _fallbackNamesList.ClearEx();
                _fallbackNamesPackage = null;
            }
        }

        public void LoadImport(ImportEntry importEntry)
        {
            if (importEntry == null)
            {
                UnloadEntry();
                return;
            }

            bool wasSameEntry = ReferenceEquals(_currentLoadedEntry, importEntry);
            loadingNewData = true;
            try
            {
                ResetInteractionFlags();
                IsObjectNameSuggestionsOpen = false;
                ObjectNameSuggestions.ClearEx();

                byte[] header = importEntry.GenerateHeader();
                EnsureHeaderByteProviderInitialized();
                OriginalHeader = header;
                headerByteProvider.ReplaceBytes(header);
                CurrentLoadedEntry = importEntry;
                if (wasSameEntry)
                {
                    OnPropertyChanged(nameof(CurrentLoadedEntry));
                    OnCurrentLoadedEntryChanged();
                }

                _exportFlagsOffset = 0;
                _packageFlagsOffset = -1;
                ApplyEntryLayout(isExport: false);

                InfoTab_Headersize_TextBox.Text = $"{ImportEntry.HeaderLength} bytes";
                Header_Hexbox_ComponentsLabel.Text = string.Empty;

                EnsureImportNamesSource(importEntry.FileRef);

                SetDisplayedObjectNames(importEntry.FileRef.findName(importEntry.ObjectName.Name), importEntry.ObjectName.Name);
                InfoTab_ImpClass_ComboBox.SelectedIndex = importEntry.FileRef.findName(importEntry.ClassName);
                InfoTab_PackageFile_ComboBox.SelectedIndex = importEntry.FileRef.findName(importEntry.PackageFile);
                InfoTab_ObjectnameIndex_TextBox.Text = importEntry.indexValue.ToString();

                RestorePendingLinkText();
                InfoTab_ClassUIndex_TextBox.Text = null;
                InfoTab_ClassDisplay_TextBox.Text = null;
                InfoTab_SuperclassUIndex_TextBox.Text = null;
                InfoTab_SuperclassDisplay_TextBox.Text = null;
                InfoTab_ArchetypeUIndex_TextBox.Text = null;
                InfoTab_ArchetypeDisplay_TextBox.Text = null;

                Header_Hexbox?.Refresh();
                HexChanged = false;
                OnPropertyChanged(nameof(ObjectIndexOffsetText));
            }
            finally
            {
                loadingNewData = false;
            }
        }

        internal void SetHexboxSelectedOffset(long v)
        {
            SelectHeaderRange(v, 1);
        }

        private void SelectHeaderRange(long offset, long length)
        {
            if (Header_Hexbox == null || headerByteProvider == null || headerByteProvider.Length <= 0)
            {
                return;
            }

            if (offset < 0 || offset >= headerByteProvider.Length)
            {
                return;
            }

            long clampedLength = Math.Min(Math.Max(0, length), headerByteProvider.Length - offset);
            Header_Hexbox.SelectionStart = offset;
            Header_Hexbox.SelectionLength = clampedLength;
        }

        private void hb1_SelectionChanged(object sender, EventArgs e)
        {
            if (Header_Hexbox == null || headerByteProvider == null || CurrentLoadedEntry?.FileRef == null)
            {
                if (Header_Hexbox_SelectedBytesLabel != null)
                {
                    Header_Hexbox_SelectedBytesLabel.Text = "Nothing Selected";
                }
                return;
            }

            try
            {
                long rawStart = Header_Hexbox.SelectionStart;
                long rawLen = Header_Hexbox.SelectionLength;
                int size = (int)headerByteProvider.Length;

                ReadOnlySpan<byte> currentData = headerByteProvider.Span;
                if (rawStart >= 0 && rawStart < size)
                {
                    int start = (int)rawStart;
                    int len = (int)Math.Clamp(rawLen, 0, size - start);
                    IMEPackage pcc = CurrentLoadedEntry.FileRef;

                    var sb = new StringBuilder(128);
                    sb.Append("Byte: ").Append(currentData[start]);
                    if (start <= currentData.Length - 4)
                    {
                        int val = EndianReader.ToInt32(currentData, start, pcc.Endian);
                        sb.Append(", Int: ").Append(val);
                        if (pcc.IsName(val))
                        {
                            sb.Append(", Name: ").Append(pcc.GetNameEntry(val));
                        }

                        switch (pcc.GetEntry(val))
                        {
                            case ExportEntry exp:
                                sb.Append(", Export: ").Append(exp.ObjectName.Instanced);
                                break;
                            case ImportEntry imp:
                                sb.Append(", Import: ").Append(imp.ObjectName.Instanced);
                                break;
                        }
                    }

                    sb.Append(" | Start=0x").Append(start.ToString("X8")).Append(' ');
                    if (len > 0)
                    {
                        sb.Append("Length=0x").Append(len.ToString("X8")).Append(' ');
                        sb.Append("End=0x").Append((start + len - 1).ToString("X8"));
                    }

                    Header_Hexbox_SelectedBytesLabel.Text = sb.ToString();
                }
                else
                {
                    Header_Hexbox_SelectedBytesLabel.Text = "Nothing Selected";
                }
            }
            catch (Exception)
            {
                Header_Hexbox_SelectedBytesLabel.Text = "Nothing Selected";
            }
        }

        private void ResetInteractionFlags()
        {
            _objectNameSaveButtonClickInProgress = false;
            _objectNameSuggestionClickInProgress = false;
            _objectIndexSaveButtonClickInProgress = false;
            _classSaveButtonClickInProgress = false;
            _superclassSaveButtonClickInProgress = false;
            _packageLinkSaveButtonClickInProgress = false;
            _archetypeSaveButtonClickInProgress = false;
        }

        private void ClearSaveButtonClickFlags(object sender, MouseEventArgs e)
        {
            ResetInteractionFlags();
        }

        internal void ClearMetadataPane()
        {
            loadingNewData = true;
            try
            {
                ResetInteractionFlags();
                CurrentObjectNameIndex = -1;
                _pendingImportClassNameIndex = -1;
                _pendingImportPackageFileNameIndex = -1;
                _exportFlagsOffset = 0;
                _packageFlagsOffset = -1;
                OriginalHeader = null;
                IsObjectNameSuggestionsOpen = false;
                ObjectNameSuggestions.ClearEx();

                InfoTab_Objectname_TextBox.Text = null;
                InfoTab_CurrentObjectname_TextBox.Text = null;
                InfoTab_PackageLinkUIndex_TextBox.Text = null;
                InfoTab_ArchetypeUIndex_TextBox.Text = null;
                InfoTab_ClassUIndex_TextBox.Text = null;
                InfoTab_SuperclassUIndex_TextBox.Text = null;
                InfoTab_ClassDisplay_TextBox.Text = null;
                InfoTab_SuperclassDisplay_TextBox.Text = null;
                InfoTab_PackageLinkDisplay_TextBox.Text = null;
                InfoTab_ArchetypeDisplay_TextBox.Text = null;
                InfoTab_ImpClass_ComboBox.SelectedIndex = -1;
                InfoTab_PackageFile_ComboBox.SelectedIndex = -1;
                InfoTab_Headersize_TextBox.Text = null;
                InfoTab_ObjectnameIndex_TextBox.Text = null;
                InfoTab_Flags_ComboBox.SetSelectedItems(null);
                InfoTab_ExportFlags_ComboBox.SetSelectedItems(null);
                InfoTab_PackageFlags_ComboBox.SetSelectedItems(null);
                InfoTab_ExportDataSize_TextBox.Text = null;
                InfoTab_ExportOffsetHex_TextBox.Text = null;
                InfoTab_ExportOffsetDec_TextBox.Text = null;
                InfoTab_GenerationNetObjectCount_TextBox.Text = null;
                InfoTab_ExportGUID_TextBox.Text = null;
                Header_Hexbox_ComponentsLabel.Text = string.Empty;
                Header_Hexbox_SelectedBytesLabel.Text = "Selected item: ";

                headerByteProvider?.Clear();
                HexChanged = false;
            }
            finally
            {
                loadingNewData = false;
            }
        }

        public override void UnloadExport()
        {
            UnloadEntry();
        }

        private void UnloadEntry()
        {
            CurrentLoadedEntry = null;
            ClearMetadataPane();
            Header_Hexbox?.Refresh();
            OnPropertyChanged(nameof(ObjectIndexOffsetText));
        }

        internal void LoadPccData(IMEPackage pcc)
        {
            RefreshAllEntriesList(pcc);
        }

        private void InfoTab_Header_ByteProvider_InternalChanged(object sender, EventArgs e)
        {
            if (loadingNewData)
            {
                return;
            }

            if (OriginalHeader != null && headerByteProvider != null)
            {
                HexChanged = !headerByteProvider.Span.SequenceEqual(OriginalHeader);
            }
            else
            {
                HexChanged = false;
            }
        }

        private bool TryWriteHeaderInt32(int offset, int value)
        {
            if (CurrentLoadedEntry?.FileRef == null || headerByteProvider == null || offset < 0 || offset + 4 > headerByteProvider.Length)
            {
                return false;
            }

            headerByteProvider.WriteBytes(offset, EndianBitConverter.GetBytes(value, CurrentLoadedEntry.FileRef.Endian));
            return true;
        }

        private bool TryWriteHeaderUInt32(int offset, uint value)
        {
            if (CurrentLoadedEntry?.FileRef == null || headerByteProvider == null || offset < 0 || offset + 4 > headerByteProvider.Length)
            {
                return false;
            }

            headerByteProvider.WriteBytes(offset, EndianBitConverter.GetBytes(value, CurrentLoadedEntry.FileRef.Endian));
            return true;
        }

        private bool TryWriteHeaderUInt64(int offset, ulong value)
        {
            if (CurrentLoadedEntry?.FileRef == null || headerByteProvider == null || offset < 0 || offset + 8 > headerByteProvider.Length)
            {
                return false;
            }

            headerByteProvider.WriteBytes(offset, EndianBitConverter.GetBytes(value, CurrentLoadedEntry.FileRef.Endian));
            return true;
        }

        private int GetPendingClassUIndex()
        {
            if (CurrentLoadedEntry is not ExportEntry || headerByteProvider == null || headerByteProvider.Length < HEADER_OFFSET_EXP_IDXCLASS + 4)
            {
                return 0;
            }

            return EndianReader.ToInt32(headerByteProvider.Span, HEADER_OFFSET_EXP_IDXCLASS, CurrentLoadedEntry.FileRef.Endian);
        }

        private int GetPendingSuperclassUIndex()
        {
            if (CurrentLoadedEntry is not ExportEntry || headerByteProvider == null || headerByteProvider.Length < HEADER_OFFSET_EXP_IDXSUPERCLASS + 4)
            {
                return 0;
            }

            return EndianReader.ToInt32(headerByteProvider.Span, HEADER_OFFSET_EXP_IDXSUPERCLASS, CurrentLoadedEntry.FileRef.Endian);
        }

        private int GetObjectNameHeaderOffset() => CurrentLoadedEntry is ExportEntry ? HEADER_OFFSET_EXP_IDXOBJECTNAME : HEADER_OFFSET_IMP_IDXOBJECTNAME;

        private int GetObjectIndexHeaderOffset() => CurrentLoadedEntry is ExportEntry ? HEADER_OFFSET_EXP_INDEXVALUE : HEADER_OFFSET_IMP_INDEXVALUE;

        private int GetLinkHeaderOffset() => CurrentLoadedEntry is ExportEntry ? HEADER_OFFSET_EXP_IDXLINK : HEADER_OFFSET_IMP_IDXLINK;

        private int GetPendingObjectNameIndex()
        {
            int offset = GetObjectNameHeaderOffset();
            if (CurrentLoadedEntry?.FileRef == null || headerByteProvider == null || headerByteProvider.Length < offset + 4)
            {
                return -1;
            }

            return EndianReader.ToInt32(headerByteProvider.Span, offset, CurrentLoadedEntry.FileRef.Endian);
        }

        private int GetPendingObjectIndex()
        {
            int offset = GetObjectIndexHeaderOffset();
            if (CurrentLoadedEntry?.FileRef == null || headerByteProvider == null || headerByteProvider.Length < offset + 4)
            {
                return 0;
            }

            return EndianReader.ToInt32(headerByteProvider.Span, offset, CurrentLoadedEntry.FileRef.Endian);
        }

        private int GetPendingImportNameIndex(int offset)
        {
            if (CurrentLoadedEntry is not ImportEntry || headerByteProvider == null || headerByteProvider.Length < offset + 4)
            {
                return -1;
            }

            return EndianReader.ToInt32(headerByteProvider.Span, offset, CurrentLoadedEntry.FileRef.Endian);
        }

        private int GetPendingLinkUIndex()
        {
            int offset = GetLinkHeaderOffset();
            if (CurrentLoadedEntry?.FileRef == null || headerByteProvider == null || headerByteProvider.Length < offset + 4)
            {
                return 0;
            }

            return EndianReader.ToInt32(headerByteProvider.Span, offset, CurrentLoadedEntry.FileRef.Endian);
        }

        private int GetPendingArchetypeUIndex()
        {
            if (CurrentLoadedEntry is not ExportEntry || headerByteProvider == null || headerByteProvider.Length < HEADER_OFFSET_EXP_IDXARCHETYPE + 4)
            {
                return 0;
            }

            return EndianReader.ToInt32(headerByteProvider.Span, HEADER_OFFSET_EXP_IDXARCHETYPE, CurrentLoadedEntry.FileRef.Endian);
        }

        internal static string FormatUIndexDisplay(IMEPackage pcc, int uIndex, string zeroDisplay)
        {
            if (uIndex == 0)
            {
                return zeroDisplay;
            }

            if (pcc != null && pcc.TryGetEntry(uIndex, out IEntry entry))
            {
                return $"{entry.UIndex} {entry.InstancedFullPath}";
            }

            return $"{uIndex} (Invalid entry)";
        }

        private static bool IsValidSuperclassCandidate(ExportEntry exportEntry, IEntry candidate)
        {
            if (exportEntry == null || candidate == null)
            {
                return false;
            }

            return exportEntry.ClassName switch
            {
                "Class" => candidate.IsClass,
                "State" => candidate.ClassName == "State",
                "Function" => candidate.ClassName == "Function",
                _ => false
            };
        }

        private void UpdateAllEntryDisplayTexts()
        {
            if (CurrentLoadedEntry is ExportEntry)
            {
                UpdateClassDisplayText();
                UpdateSuperclassDisplayText();
                UpdatePackageLinkDisplayText();
                UpdateArchetypeDisplayText();
            }
            else if (CurrentLoadedEntry is ImportEntry)
            {
                UpdatePackageLinkDisplayText();
            }
        }

        private void UpdateClassDisplayText()
        {
            InfoTab_ClassDisplay_TextBox.Text = CurrentLoadedEntry is ExportEntry exportEntry
                ? FormatUIndexDisplay(exportEntry.FileRef, GetPendingClassUIndex(), ZeroUIndexClassEntry.Instance.ToString())
                : string.Empty;
        }

        private void UpdateSuperclassDisplayText()
        {
            InfoTab_SuperclassDisplay_TextBox.Text = CurrentLoadedEntry is ExportEntry exportEntry
                ? FormatUIndexDisplay(exportEntry.FileRef, GetPendingSuperclassUIndex(), ZeroUIndexClassEntry.Instance.ToString())
                : string.Empty;
        }

        private void UpdatePackageLinkDisplayText()
        {
            InfoTab_PackageLinkDisplay_TextBox.Text = CurrentLoadedEntry != null
                ? FormatUIndexDisplay(CurrentLoadedEntry.FileRef, GetPendingLinkUIndex(), "0: Top Level")
                : string.Empty;
        }

        private void UpdateArchetypeDisplayText()
        {
            InfoTab_ArchetypeDisplay_TextBox.Text = CurrentLoadedEntry is ExportEntry exportEntry
                ? FormatUIndexDisplay(exportEntry.FileRef, GetPendingArchetypeUIndex(), "0: None")
                : string.Empty;
        }

        private void PickMetadataEntry(Predicate<IEntry> predicate, int currentUIndex, string directionsText, string noOptionLabel, Func<int, bool> commitAction)
        {
            if (CurrentLoadedEntry?.FileRef == null)
            {
                return;
            }

            IMEPackage pcc = CurrentLoadedEntry.FileRef;
            object defaultItem = currentUIndex != 0 && pcc.TryGetEntry(currentUIndex, out IEntry currentEntry)
                ? currentEntry
                : noOptionLabel;

            var (selectedNoOption, selectedEntry) = EntrySelector.GetEntryWithNoOption<IEntry>(
                Window.GetWindow(this),
                pcc,
                directionsText,
                predicate: predicate,
                defaultItem: defaultItem,
                selectLastItemByDefault: true,
                noOptionLabel: noOptionLabel);

            if (!selectedNoOption && selectedEntry == null)
            {
                return;
            }

            commitAction(selectedNoOption ? 0 : selectedEntry.UIndex);
        }

        private void SetDisplayedObjectNames(int objectNameIndex, string currentObjectName = null)
        {
            bool wasLoading = loadingNewData;
            loadingNewData = true;
            try
            {
                CurrentObjectNameIndex = objectNameIndex;
                InfoTab_Objectname_TextBox.Text = objectNameIndex >= 0 && CurrentLoadedEntry?.FileRef?.IsName(objectNameIndex) == true
                    ? CurrentLoadedEntry.FileRef.GetNameEntry(objectNameIndex)
                    : null;
                InfoTab_CurrentObjectname_TextBox.Text = currentObjectName ?? CurrentLoadedEntry?.ObjectName.Name;
            }
            finally
            {
                loadingNewData = wasLoading;
            }
        }

        private void RestorePendingObjectNameText()
        {
            IsObjectNameSuggestionsOpen = false;
            ObjectNameSuggestions.ClearEx();
            if (CurrentLoadedEntry == null)
            {
                bool wasLoading = loadingNewData;
                loadingNewData = true;
                try
                {
                    InfoTab_Objectname_TextBox.Text = null;
                }
                finally
                {
                    loadingNewData = wasLoading;
                }
                return;
            }

            SetDisplayedObjectNames(GetPendingObjectNameIndex());
        }

        private void RestorePendingObjectIndexText()
        {
            InfoTab_ObjectnameIndex_TextBox.Text = GetPendingObjectIndex().ToString();
        }

        private void RestorePendingLinkText()
        {
            InfoTab_PackageLinkUIndex_TextBox.Text = GetPendingLinkUIndex().ToString();
            UpdatePackageLinkDisplayText();
        }

        private void RestorePendingClassText()
        {
            InfoTab_ClassUIndex_TextBox.Text = GetPendingClassUIndex().ToString();
            UpdateClassDisplayText();
        }

        private void RestorePendingSuperclassText()
        {
            InfoTab_SuperclassUIndex_TextBox.Text = GetPendingSuperclassUIndex().ToString();
            UpdateSuperclassDisplayText();
        }

        private void RestorePendingArchetypeText()
        {
            InfoTab_ArchetypeUIndex_TextBox.Text = GetPendingArchetypeUIndex().ToString();
            UpdateArchetypeDisplayText();
        }

        private bool TryCommitClassText(bool showError, bool saveImmediately = false)
        {
            if (loadingNewData || CurrentLoadedEntry is not ExportEntry exportEntry)
            {
                return false;
            }

            IMEPackage pcc = exportEntry.FileRef;
            if (!int.TryParse(InfoTab_ClassUIndex_TextBox.Text?.Trim(), out int uIndex)
                || (uIndex != 0 && !pcc.IsEntry(uIndex)))
            {
                if (showError)
                {
                    MessageBox.Show("Enter a valid export/import number for Class.");
                }

                RestorePendingClassText();
                return false;
            }

            if (uIndex != 0 && (!pcc.TryGetEntry(uIndex, out IEntry classEntry) || !classEntry.IsClass))
            {
                if (showError)
                {
                    MessageBox.Show("Class must be a valid Class entry or 0.");
                }

                RestorePendingClassText();
                return false;
            }

            if (uIndex == exportEntry.UIndex)
            {
                if (showError)
                {
                    MessageBox.Show("Cannot set class to self, this will cause infinite recursion in game.");
                }

                RestorePendingClassText();
                return false;
            }

            if (!TryWriteHeaderInt32(HEADER_OFFSET_EXP_IDXCLASS, uIndex))
            {
                RestorePendingClassText();
                return false;
            }

            InfoTab_ClassUIndex_TextBox.Text = uIndex.ToString();
            Header_Hexbox?.Refresh();
            UpdateClassDisplayText();

            if (saveImmediately)
            {
                SaveHeaderChangesImmediatelyIfNeeded();
            }

            return true;
        }

        private bool TryCommitSuperclassText(bool showError, bool saveImmediately = false)
        {
            if (loadingNewData || CurrentLoadedEntry is not ExportEntry exportEntry)
            {
                return false;
            }

            IMEPackage pcc = exportEntry.FileRef;
            if (!int.TryParse(InfoTab_SuperclassUIndex_TextBox.Text?.Trim(), out int uIndex)
                || (uIndex != 0 && !pcc.IsEntry(uIndex)))
            {
                if (showError)
                {
                    MessageBox.Show("Enter a valid export/import number for Superclass.");
                }

                RestorePendingSuperclassText();
                return false;
            }

            if (uIndex != 0 && (!pcc.TryGetEntry(uIndex, out IEntry superEntry) || !IsValidSuperclassCandidate(exportEntry, superEntry)))
            {
                if (showError)
                {
                    MessageBox.Show("Superclass must be a valid superclass entry for this export.");
                }

                RestorePendingSuperclassText();
                return false;
            }

            if (WouldCreateSuperclassCycle(exportEntry, uIndex))
            {
                if (showError)
                {
                    MessageBox.Show("Cannot set superclass to self or a subclass, this will cause infinite recursion in game.");
                }

                RestorePendingSuperclassText();
                return false;
            }

            if (!TryWriteHeaderInt32(HEADER_OFFSET_EXP_IDXSUPERCLASS, uIndex))
            {
                RestorePendingSuperclassText();
                return false;
            }

            InfoTab_SuperclassUIndex_TextBox.Text = uIndex.ToString();
            Header_Hexbox?.Refresh();
            UpdateSuperclassDisplayText();

            if (saveImmediately)
            {
                SaveHeaderChangesImmediatelyIfNeeded();
            }

            return true;
        }

        private bool TryCommitPackageLinkText(bool showError, bool saveImmediately = false)
        {
            if (loadingNewData || CurrentLoadedEntry?.FileRef == null)
            {
                return false;
            }

            IMEPackage pcc = CurrentLoadedEntry.FileRef;
            if (!int.TryParse(InfoTab_PackageLinkUIndex_TextBox.Text?.Trim(), out int uIndex)
                || (uIndex != 0 && !pcc.IsEntry(uIndex)))
            {
                if (showError)
                {
                    MessageBox.Show("Enter a valid export/import number for Link.");
                }

                RestorePendingLinkText();
                return false;
            }

            if (WouldCreateLinkCycle(CurrentLoadedEntry, uIndex))
            {
                if (showError)
                {
                    MessageBox.Show("Cannot link to self or a descendant, this will cause infinite recursion.");
                }

                RestorePendingLinkText();
                return false;
            }

            if (!TryWriteHeaderInt32(GetLinkHeaderOffset(), uIndex))
            {
                RestorePendingLinkText();
                return false;
            }

            InfoTab_PackageLinkUIndex_TextBox.Text = uIndex.ToString();
            Header_Hexbox?.Refresh();
            UpdatePackageLinkDisplayText();

            if (saveImmediately)
            {
                SaveHeaderChangesImmediatelyIfNeeded();
            }

            return true;
        }

        private bool TryCommitArchetypeText(bool showError, bool saveImmediately = false)
        {
            if (loadingNewData || CurrentLoadedEntry is not ExportEntry exportEntry)
            {
                return false;
            }

            IMEPackage pcc = exportEntry.FileRef;
            if (!int.TryParse(InfoTab_ArchetypeUIndex_TextBox.Text?.Trim(), out int uIndex)
                || (uIndex != 0 && !pcc.IsEntry(uIndex)))
            {
                if (showError)
                {
                    MessageBox.Show("Enter a valid export/import number for Archetype.");
                }

                RestorePendingArchetypeText();
                return false;
            }

            if (uIndex == exportEntry.UIndex)
            {
                if (showError)
                {
                    MessageBox.Show("Cannot set archetype to self, this will cause infinite recursion in game.");
                }

                RestorePendingArchetypeText();
                return false;
            }

            if (!TryWriteHeaderInt32(HEADER_OFFSET_EXP_IDXARCHETYPE, uIndex))
            {
                RestorePendingArchetypeText();
                return false;
            }

            InfoTab_ArchetypeUIndex_TextBox.Text = uIndex.ToString();
            Header_Hexbox?.Refresh();
            UpdateArchetypeDisplayText();

            if (saveImmediately)
            {
                SaveHeaderChangesImmediatelyIfNeeded();
            }

            return true;
        }

        internal static List<IndexedName> BuildObjectNameSuggestions(IMEPackage pcc, string text)
        {
            var suggestions = new List<IndexedName>();
            if (pcc == null)
            {
                return suggestions;
            }

            string filter = text?.Trim();
            if (string.IsNullOrEmpty(filter))
            {
                return suggestions;
            }

            IndexedName exactMatch = null;
            var startsWithMatches = new List<IndexedName>(MaxObjectNameSuggestions);
            var containsMatches = new List<IndexedName>(MaxObjectNameSuggestions);
            IReadOnlyList<string> names = pcc.Names;

            for (int i = 0; i < names.Count; i++)
            {
                string name = names[i];
                if (string.IsNullOrEmpty(name))
                {
                    continue;
                }

                if (exactMatch == null && string.Equals(name, filter, StringComparison.OrdinalIgnoreCase))
                {
                    exactMatch = new IndexedName(i, name);
                }
                else if (name.StartsWith(filter, StringComparison.OrdinalIgnoreCase))
                {
                    if (startsWithMatches.Count < MaxObjectNameSuggestions)
                    {
                        startsWithMatches.Add(new IndexedName(i, name));
                    }
                }
                else if (containsMatches.Count < MaxObjectNameSuggestions && name.Contains(filter, StringComparison.OrdinalIgnoreCase))
                {
                    containsMatches.Add(new IndexedName(i, name));
                }

                if (exactMatch != null && startsWithMatches.Count >= MaxObjectNameSuggestions - 1)
                {
                    break;
                }
            }

            if (exactMatch != null)
            {
                suggestions.Add(exactMatch);
            }

            int remaining = MaxObjectNameSuggestions - suggestions.Count;
            if (remaining > 0 && startsWithMatches.Count > 0)
            {
                int take = Math.Min(remaining, startsWithMatches.Count);
                for (int i = 0; i < take; i++)
                {
                    suggestions.Add(startsWithMatches[i]);
                }
            }

            remaining = MaxObjectNameSuggestions - suggestions.Count;
            if (remaining > 0 && containsMatches.Count > 0)
            {
                int take = Math.Min(remaining, containsMatches.Count);
                for (int i = 0; i < take; i++)
                {
                    suggestions.Add(containsMatches[i]);
                }
            }

            return suggestions;
        }

        private void RefreshObjectNameSuggestions(string text)
        {
            if (loadingNewData || CurrentLoadedEntry?.FileRef == null)
            {
                IsObjectNameSuggestionsOpen = false;
                ObjectNameSuggestions.ClearEx();
                return;
            }

            List<IndexedName> suggestions = BuildObjectNameSuggestions(CurrentLoadedEntry.FileRef, text);
            ObjectNameSuggestions.ReplaceAll(suggestions);
            IsObjectNameSuggestionsOpen = suggestions.Count > 0;
            InfoTab_ObjectnameSuggestions_ListBox.SelectedIndex = -1;
        }

        private bool TryCommitObjectNameText(bool allowPromptForNewName, bool saveImmediately = false)
        {
            if (loadingNewData || CurrentLoadedEntry?.FileRef == null)
            {
                return false;
            }

            string text = InfoTab_Objectname_TextBox.Text?.Trim();
            if (string.IsNullOrEmpty(text))
            {
                return false;
            }

            IMEPackage pcc = CurrentLoadedEntry.FileRef;
            int selectedNameIndex = pcc.findName(text);
            if (selectedNameIndex < 0)
            {
                if (!allowPromptForNewName)
                {
                    return false;
                }

                selectedNameIndex = pcc.FindNameOrAdd(text);
            }

            IsObjectNameSuggestionsOpen = false;
            if (!TryWriteHeaderInt32(GetObjectNameHeaderOffset(), selectedNameIndex))
            {
                RestorePendingObjectNameText();
                return false;
            }

            Header_Hexbox?.Refresh();
            SetDisplayedObjectNames(selectedNameIndex);

            if (saveImmediately)
            {
                SaveHeaderChangesImmediatelyIfNeeded();
            }

            return true;
        }

        private void Info_ObjectNameTextBox_LostOrCancelled()
        {
            IsObjectNameSuggestionsOpen = false;
            if (!TryCommitObjectNameText(false))
            {
                RestorePendingObjectNameText();
            }
        }

        private bool TryCommitObjectIndexText(bool showError, bool saveImmediately = false)
        {
            if (loadingNewData || CurrentLoadedEntry == null)
            {
                return false;
            }

            if (!int.TryParse(InfoTab_ObjectnameIndex_TextBox.Text?.Trim(), out int objectIndex))
            {
                if (showError)
                {
                    MessageBox.Show("Enter a valid integer for Object index.");
                }

                RestorePendingObjectIndexText();
                return false;
            }

            if (!TryWriteHeaderInt32(GetObjectIndexHeaderOffset(), objectIndex))
            {
                RestorePendingObjectIndexText();
                return false;
            }

            InfoTab_ObjectnameIndex_TextBox.Text = objectIndex.ToString();
            Header_Hexbox?.Refresh();

            if (saveImmediately)
            {
                SaveHeaderChangesImmediatelyIfNeeded();
            }

            return true;
        }

        private void InfoTab_ObjectnameIndex_TextBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Return)
            {
                TryCommitObjectIndexText(true, true);
                e.Handled = true;
            }
        }

        private void InfoTab_ObjectnameIndex_TextBox_LostFocus(object sender, RoutedEventArgs e)
        {
            if (_objectIndexSaveButtonClickInProgress)
            {
                return;
            }

            TryCommitObjectIndexText(false);
        }

        private void InfoTab_ObjectnameIndexCommit_Button_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _objectIndexSaveButtonClickInProgress = true;
        }

        private void InfoTab_ObjectnameIndexCommit_Button_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                TryCommitObjectIndexText(true, true);
            }
            finally
            {
                _objectIndexSaveButtonClickInProgress = false;
            }
        }

        private void InfoTab_ClassPick_Button_Click(object sender, RoutedEventArgs e)
        {
            if (CurrentLoadedEntry is not ExportEntry exportEntry)
            {
                return;
            }

            PickMetadataEntry(
                entry => entry.IsClass && entry.UIndex != exportEntry.UIndex,
                GetPendingClassUIndex(),
                "Select a class for this entry.",
                ZeroUIndexClassEntry.Instance.ToString(),
                TryCommitClassTextFromPicker);
        }

        private void InfoTab_ClassDisplay_TextBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            InfoTab_ClassPick_Button_Click(sender, e);
        }

        private void InfoTab_SuperclassPick_Button_Click(object sender, RoutedEventArgs e)
        {
            if (CurrentLoadedEntry is not ExportEntry exportEntry)
            {
                return;
            }

            PickMetadataEntry(
                entry => IsValidSuperclassCandidate(exportEntry, entry) && !WouldCreateSuperclassCycle(exportEntry, entry.UIndex),
                GetPendingSuperclassUIndex(),
                "Select a superclass for this entry.",
                ZeroUIndexClassEntry.Instance.ToString(),
                TryCommitSuperclassTextFromPicker);
        }

        private void InfoTab_SuperclassDisplay_TextBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            InfoTab_SuperclassPick_Button_Click(sender, e);
        }

        private void InfoTab_PackageLinkPick_Button_Click(object sender, RoutedEventArgs e)
        {
            if (CurrentLoadedEntry == null)
            {
                return;
            }

            IEntry current = CurrentLoadedEntry;
            PickMetadataEntry(
                entry => !WouldCreateLinkCycle(current, entry.UIndex),
                GetPendingLinkUIndex(),
                "Select a parent link for this entry.",
                "0: Top Level",
                TryCommitPackageLinkTextFromPicker);
        }

        private void InfoTab_PackageLinkDisplay_TextBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            InfoTab_PackageLinkPick_Button_Click(sender, e);
        }

        private void InfoTab_ArchetypePick_Button_Click(object sender, RoutedEventArgs e)
        {
            if (CurrentLoadedEntry is not ExportEntry exportEntry)
            {
                return;
            }

            PickMetadataEntry(
                entry => entry.UIndex != exportEntry.UIndex,
                GetPendingArchetypeUIndex(),
                "Select an archetype for this entry.",
                "0: None",
                TryCommitArchetypeTextFromPicker);
        }

        private void InfoTab_ArchetypeDisplay_TextBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            InfoTab_ArchetypePick_Button_Click(sender, e);
        }

        private bool TryCommitClassTextFromPicker(int uIndex)
        {
            InfoTab_ClassUIndex_TextBox.Text = uIndex.ToString();
            return TryCommitClassText(true, true);
        }

        private bool TryCommitSuperclassTextFromPicker(int uIndex)
        {
            InfoTab_SuperclassUIndex_TextBox.Text = uIndex.ToString();
            return TryCommitSuperclassText(true, true);
        }

        private bool TryCommitPackageLinkTextFromPicker(int uIndex)
        {
            InfoTab_PackageLinkUIndex_TextBox.Text = uIndex.ToString();
            return TryCommitPackageLinkText(true, true);
        }

        private bool TryCommitArchetypeTextFromPicker(int uIndex)
        {
            InfoTab_ArchetypeUIndex_TextBox.Text = uIndex.ToString();
            return TryCommitArchetypeText(true, true);
        }

        private void Info_PackageFileComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!loadingNewData && CurrentLoadedEntry is ImportEntry importEntry && InfoTab_PackageFile_ComboBox.SelectedIndex >= 0)
            {
                int selectedNameIndex = InfoTab_PackageFile_ComboBox.SelectedIndex;
                int noneIndex = importEntry.FileRef.findName("None");
                if (noneIndex >= 0 && selectedNameIndex == noneIndex)
                {
                    MessageBox.Show("Cannot set Package File to 'None', this is not allowed by the game engine.");
                    int restoreIndex = GetPendingImportNameIndex(HEADER_OFFSET_IMP_IDXPACKAGEFILE);
                    if (restoreIndex < 0)
                    {
                        restoreIndex = importEntry.FileRef.findName(importEntry.PackageFile);
                    }

                    loadingNewData = true;
                    try
                    {
                        InfoTab_PackageFile_ComboBox.SelectedIndex = restoreIndex;
                    }
                    finally
                    {
                        loadingNewData = false;
                    }
                    return;
                }

                if (TryWriteHeaderInt32(HEADER_OFFSET_IMP_IDXPACKAGEFILE, selectedNameIndex))
                {
                    Header_Hexbox?.Refresh();
                }
            }
        }

        private void Info_ImpClassComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!loadingNewData && CurrentLoadedEntry is ImportEntry && InfoTab_ImpClass_ComboBox.SelectedIndex >= 0)
            {
                int selectedNameIndex = InfoTab_ImpClass_ComboBox.SelectedIndex;
                if (TryWriteHeaderInt32(HEADER_OFFSET_IMP_IDXCLASSNAME, selectedNameIndex))
                {
                    Header_Hexbox?.Refresh();
                }
            }
        }

        private void InfoTab_Objectname_TextBox_GotFocus(object sender, RoutedEventArgs e)
        {
            if (CurrentLoadedEntry != null)
            {
                SelectHeaderRange(GetObjectNameHeaderOffset(), 4);
            }
        }

        private void InfoTab_Class_ComboBox_GotFocus(object sender, RoutedEventArgs e)
        {
            if (CurrentLoadedEntry is ExportEntry)
            {
                SelectHeaderRange(HEADER_OFFSET_EXP_IDXCLASS, 4);
            }
        }

        private void InfoTab_ClassUIndex_TextBox_GotFocus(object sender, RoutedEventArgs e)
        {
            if (CurrentLoadedEntry is ExportEntry)
            {
                SelectHeaderRange(HEADER_OFFSET_EXP_IDXCLASS, 4);
            }
        }

        private void InfoTab_ImpClass_ComboBox_GotFocus(object sender, RoutedEventArgs e)
        {
            if (CurrentLoadedEntry is ImportEntry)
            {
                SelectHeaderRange(HEADER_OFFSET_IMP_IDXCLASSNAME, 4);
            }
        }

        private void InfoTab_Superclass_ComboBox_GotFocus(object sender, RoutedEventArgs e)
        {
            if (CurrentLoadedEntry is ExportEntry)
            {
                SelectHeaderRange(HEADER_OFFSET_EXP_IDXSUPERCLASS, 4);
            }
        }

        private void InfoTab_SuperclassUIndex_TextBox_GotFocus(object sender, RoutedEventArgs e)
        {
            if (CurrentLoadedEntry is ExportEntry)
            {
                SelectHeaderRange(HEADER_OFFSET_EXP_IDXSUPERCLASS, 4);
            }
        }

        private void InfoTab_PackageLink_ComboBox_GotFocus(object sender, RoutedEventArgs e)
        {
            if (CurrentLoadedEntry != null)
            {
                SelectHeaderRange(GetLinkHeaderOffset(), 4);
            }
        }

        private void InfoTab_PackageLinkUIndex_TextBox_GotFocus(object sender, RoutedEventArgs e)
        {
            if (CurrentLoadedEntry != null)
            {
                SelectHeaderRange(GetLinkHeaderOffset(), 4);
            }
        }

        private void InfoTab_PackageFile_ComboBox_GotFocus(object sender, RoutedEventArgs e)
        {
            if (CurrentLoadedEntry is ImportEntry)
            {
                SelectHeaderRange(HEADER_OFFSET_IMP_IDXPACKAGEFILE, 4);
            }
        }

        private void InfoTab_Archetype_ComboBox_GotFocus(object sender, RoutedEventArgs e)
        {
            if (CurrentLoadedEntry is ExportEntry)
            {
                SelectHeaderRange(HEADER_OFFSET_EXP_IDXARCHETYPE, 4);
            }
        }

        private void InfoTab_ArchetypeUIndex_TextBox_GotFocus(object sender, RoutedEventArgs e)
        {
            if (CurrentLoadedEntry is ExportEntry)
            {
                SelectHeaderRange(HEADER_OFFSET_EXP_IDXARCHETYPE, 4);
            }
        }

        private void InfoTab_Flags_ComboBox_GotFocus(object sender, RoutedEventArgs e)
        {
            if (CurrentLoadedEntry is ExportEntry)
            {
                SelectHeaderRange(HEADER_OFFSET_EXP_OBJECTFLAGS, 8);
            }
        }

        private void InfoTab_ExportFlags_ComboBox_GotFocus(object sender, RoutedEventArgs e)
        {
            if (CurrentLoadedEntry is ExportEntry exportEntry
                && headerByteProvider != null
                && TryGetExportDynamicOffsets(exportEntry, headerByteProvider.Span, out int exportFlagsOffset, out _, out _, out _))
            {
                _exportFlagsOffset = exportFlagsOffset;
                SelectHeaderRange(exportFlagsOffset, 4);
            }
        }

        private void InfoTab_ObjectNameIndex_ComboBox_GotFocus(object sender, RoutedEventArgs e)
        {
            if (CurrentLoadedEntry != null)
            {
                SelectHeaderRange(GetObjectIndexHeaderOffset(), 4);
            }
        }

        /// <summary>
        /// Handler for when the objectflags combobox item changes value.
        /// Toggles only the changed flag bit so undocumented/unknown bits are preserved.
        /// </summary>
        private void InfoTab_Flags_ComboBox_ItemSelectionChanged(object sender, ItemSelectionChangedEventArgs e)
        {
            if (loadingNewData
                || CurrentLoadedEntry is not ExportEntry exportEntry
                || headerByteProvider == null
                || headerByteProvider.Length < HEADER_OFFSET_EXP_OBJECTFLAGS + 8
                || e.Item is not EObjectFlags toggledFlag)
            {
                return;
            }

            ulong currentFlags = EndianReader.ToUInt64(headerByteProvider.Span, HEADER_OFFSET_EXP_OBJECTFLAGS, exportEntry.FileRef.Endian);
            ulong updatedFlags = e.IsSelected
                ? currentFlags | (ulong)toggledFlag
                : currentFlags & ~(ulong)toggledFlag;

            if (TryWriteHeaderUInt64(HEADER_OFFSET_EXP_OBJECTFLAGS, updatedFlags))
            {
                Header_Hexbox?.Refresh();
            }
        }

        private void InfoTab_ClassUIndex_TextBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Return)
            {
                TryCommitClassText(true, true);
                e.Handled = true;
            }
        }

        private void InfoTab_ClassUIndex_TextBox_LostFocus(object sender, RoutedEventArgs e)
        {
            if (_classSaveButtonClickInProgress)
            {
                return;
            }

            TryCommitClassText(false);
        }

        private void InfoTab_ClassUIndexCommit_Button_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _classSaveButtonClickInProgress = true;
        }

        private void InfoTab_ClassUIndexCommit_Button_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                TryCommitClassText(true, true);
            }
            finally
            {
                _classSaveButtonClickInProgress = false;
            }
        }

        private void InfoTab_SuperclassUIndex_TextBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Return)
            {
                TryCommitSuperclassText(true, true);
                e.Handled = true;
            }
        }

        private void InfoTab_SuperclassUIndex_TextBox_LostFocus(object sender, RoutedEventArgs e)
        {
            if (_superclassSaveButtonClickInProgress)
            {
                return;
            }

            TryCommitSuperclassText(false);
        }

        private void InfoTab_SuperclassUIndexCommit_Button_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _superclassSaveButtonClickInProgress = true;
        }

        private void InfoTab_SuperclassUIndexCommit_Button_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                TryCommitSuperclassText(true, true);
            }
            finally
            {
                _superclassSaveButtonClickInProgress = false;
            }
        }

        /// <summary>
        /// Handler for when the exportflags combobox item changes value.
        /// Uses the dynamically computed ExportFlags offset and preserves undocumented bits.
        /// </summary>
        private void InfoTab_ExportFlags_ComboBox_ItemSelectionChanged(object sender, ItemSelectionChangedEventArgs e)
        {
            if (loadingNewData
                || CurrentLoadedEntry is not ExportEntry exportEntry
                || headerByteProvider == null
                || e.Item is not EExportFlags toggledFlag
                || !TryGetExportDynamicOffsets(exportEntry, headerByteProvider.Span, out int exportFlagsOffset, out _, out _, out _))
            {
                return;
            }

            _exportFlagsOffset = exportFlagsOffset;
            uint currentFlags = EndianReader.ToUInt32(headerByteProvider.Span, exportFlagsOffset, exportEntry.FileRef.Endian);
            uint updatedFlags;
            bool resyncFlagsUi = false;

            if (toggledFlag == EExportFlags.AllFlags)
            {
                updatedFlags = e.IsSelected ? uint.MaxValue : 0u;
                resyncFlagsUi = true;
            }
            else
            {
                updatedFlags = e.IsSelected
                    ? currentFlags | (uint)toggledFlag
                    : currentFlags & ~(uint)toggledFlag;
                resyncFlagsUi = currentFlags == uint.MaxValue || updatedFlags == uint.MaxValue;
            }

            if (resyncFlagsUi)
            {
                EExportFlags finalFlags = (EExportFlags)updatedFlags;
                InfoTab_ExportFlags_ComboBox.SetSelectedItems(flag => finalFlags.Has((EExportFlags)flag));
            }

            if (TryWriteHeaderUInt32(exportFlagsOffset, updatedFlags))
            {
                Header_Hexbox?.Refresh();
            }
        }

        private void EnsureHeaderByteProviderInitialized()
        {
            if (headerByteProvider != null)
            {
                return;
            }

            headerByteProvider = new ReadOptimizedByteProvider();
            if (Header_Hexbox != null)
            {
                Header_Hexbox.ByteProvider = headerByteProvider;
            }
            headerByteProvider.Changed += InfoTab_Header_ByteProvider_InternalChanged;
        }

        private void AttachHostWindowEvents()
        {
            Window hostWindow = Window.GetWindow(this);
            if (ReferenceEquals(hostWindow, _hostWindow))
            {
                return;
            }

            DetachHostWindowEvents();
            _hostWindow = hostWindow;
            if (_hostWindow != null)
            {
                _hostWindow.Deactivated += HostWindow_DismissSuggestions;
                _hostWindow.LocationChanged += HostWindow_DismissSuggestions;
            }
        }

        private void DetachHostWindowEvents()
        {
            if (_hostWindow != null)
            {
                _hostWindow.Deactivated -= HostWindow_DismissSuggestions;
                _hostWindow.LocationChanged -= HostWindow_DismissSuggestions;
                _hostWindow = null;
            }
        }

        private void HostWindow_DismissSuggestions(object sender, EventArgs e)
        {
            IsObjectNameSuggestionsOpen = false;
        }

        private void MetadataEditor_Loaded(object sender, RoutedEventArgs e)
        {
            if (_isDisposed)
            {
                return;
            }

            AttachHostWindowEvents();
            if (!ControlLoaded)
            {
                EnsureHeaderByteProviderInitialized();
                if (Header_Hexbox != null)
                {
                    if (Header_Hexbox.ByteProvider == null)
                    {
                        Header_Hexbox.ByteProvider = headerByteProvider;
                    }

                    Header_Hexbox.SelectionStartChanged -= hb1_SelectionChanged;
                    Header_Hexbox.SelectionLengthChanged -= hb1_SelectionChanged;
                    Header_Hexbox.SelectionStartChanged += hb1_SelectionChanged;
                    Header_Hexbox.SelectionLengthChanged += hb1_SelectionChanged;
                }

                if (CurrentLoadedEntry != null && headerByteProvider.Length == 0)
                {
                    byte[] header = CurrentLoadedEntry.GenerateHeader();
                    OriginalHeader = header;
                    loadingNewData = true;
                    try
                    {
                        headerByteProvider.ReplaceBytes(header);
                    }
                    finally
                    {
                        loadingNewData = false;
                    }
                }

                ControlLoaded = true;
            }
        }

        private void MetadataEditor_Unloaded(object sender, RoutedEventArgs e)
        {
            IsObjectNameSuggestionsOpen = false;
            ResetInteractionFlags();
            DetachHostWindowEvents();
        }

        private void InfoTab_PackageLinkUIndex_TextBox_LostFocus(object sender, RoutedEventArgs e)
        {
            if (_packageLinkSaveButtonClickInProgress)
            {
                return;
            }

            TryCommitPackageLinkText(false);
        }

        private void InfoTab_PackageLinkUIndex_TextBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Return)
            {
                TryCommitPackageLinkText(true, true);
                e.Handled = true;
            }
        }

        private void InfoTab_PackageLinkUIndexCommit_Button_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _packageLinkSaveButtonClickInProgress = true;
        }

        private void InfoTab_PackageLinkUIndexCommit_Button_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                TryCommitPackageLinkText(true, true);
            }
            finally
            {
                _packageLinkSaveButtonClickInProgress = false;
            }
        }

        private void InfoTab_ArchetypeUIndex_TextBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Return)
            {
                TryCommitArchetypeText(true, true);
                e.Handled = true;
            }
        }

        private void InfoTab_ArchetypeUIndex_TextBox_LostFocus(object sender, RoutedEventArgs e)
        {
            if (_archetypeSaveButtonClickInProgress)
            {
                return;
            }

            TryCommitArchetypeText(false);
        }

        private void InfoTab_ArchetypeUIndexCommit_Button_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _archetypeSaveButtonClickInProgress = true;
        }

        private void InfoTab_ArchetypeUIndexCommit_Button_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                TryCommitArchetypeText(true, true);
            }
            finally
            {
                _archetypeSaveButtonClickInProgress = false;
            }
        }

        private void InfoTab_Objectname_TextBox_LostFocus(object sender, RoutedEventArgs e)
        {
            if (_objectNameSaveButtonClickInProgress || _objectNameSuggestionClickInProgress)
            {
                return;
            }

            Info_ObjectNameTextBox_LostOrCancelled();
        }

        private void InfoTab_Objectname_TextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            RefreshObjectNameSuggestions(InfoTab_Objectname_TextBox.Text);
        }

        private void ApplyObjectNameSuggestion(IndexedName selectedName)
        {
            if (selectedName == null)
            {
                return;
            }

            bool wasLoading = loadingNewData;
            loadingNewData = true;
            try
            {
                InfoTab_Objectname_TextBox.Text = selectedName.Name;
                InfoTab_Objectname_TextBox.CaretIndex = InfoTab_Objectname_TextBox.Text.Length;
            }
            finally
            {
                loadingNewData = wasLoading;
            }

            IsObjectNameSuggestionsOpen = false;
            InfoTab_Objectname_TextBox.Focus();
        }

        private void InfoTab_Objectname_TextBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.Down:
                    if (!IsObjectNameSuggestionsOpen || ObjectNameSuggestions.Count == 0)
                    {
                        return;
                    }

                    if (InfoTab_ObjectnameSuggestions_ListBox.SelectedIndex < ObjectNameSuggestions.Count - 1)
                    {
                        InfoTab_ObjectnameSuggestions_ListBox.SelectedIndex++;
                    }
                    else if (InfoTab_ObjectnameSuggestions_ListBox.SelectedIndex < 0)
                    {
                        InfoTab_ObjectnameSuggestions_ListBox.SelectedIndex = 0;
                    }
                    InfoTab_ObjectnameSuggestions_ListBox.ScrollIntoView(InfoTab_ObjectnameSuggestions_ListBox.SelectedItem);
                    e.Handled = true;
                    break;
                case Key.Up:
                    if (!IsObjectNameSuggestionsOpen || ObjectNameSuggestions.Count == 0)
                    {
                        return;
                    }

                    if (InfoTab_ObjectnameSuggestions_ListBox.SelectedIndex > 0)
                    {
                        InfoTab_ObjectnameSuggestions_ListBox.SelectedIndex--;
                    }
                    else
                    {
                        InfoTab_ObjectnameSuggestions_ListBox.SelectedIndex = -1;
                    }
                    if (InfoTab_ObjectnameSuggestions_ListBox.SelectedItem is not null)
                    {
                        InfoTab_ObjectnameSuggestions_ListBox.ScrollIntoView(InfoTab_ObjectnameSuggestions_ListBox.SelectedItem);
                    }
                    e.Handled = true;
                    break;
                case Key.Tab:
                    if (IsObjectNameSuggestionsOpen && InfoTab_ObjectnameSuggestions_ListBox.SelectedItem is IndexedName tabSelected)
                    {
                        ApplyObjectNameSuggestion(tabSelected);
                        e.Handled = true;
                    }
                    break;
                case Key.Return:
                    if (IsObjectNameSuggestionsOpen && InfoTab_ObjectnameSuggestions_ListBox.SelectedItem is IndexedName enterSelected)
                    {
                        ApplyObjectNameSuggestion(enterSelected);
                    }
                    TryCommitObjectNameText(true, true);
                    e.Handled = true;
                    break;
                case Key.Escape:
                    if (IsObjectNameSuggestionsOpen)
                    {
                        IsObjectNameSuggestionsOpen = false;
                    }
                    else
                    {
                        RestorePendingObjectNameText();
                    }
                    e.Handled = true;
                    break;
            }
        }

        private void InfoTab_ObjectnameSave_Button_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _objectNameSaveButtonClickInProgress = true;
        }

        private void InfoTab_ObjectnameSuggestions_ListBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject) != null)
            {
                _objectNameSuggestionClickInProgress = true;
            }
        }

        private void InfoTab_ObjectnameSuggestions_ListBox_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!_objectNameSuggestionClickInProgress)
            {
                return;
            }

            try
            {
                ListBoxItem clickedItem = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
                if (clickedItem?.DataContext is IndexedName selectedName)
                {
                    ApplyObjectNameSuggestion(selectedName);
                }
            }
            finally
            {
                _objectNameSuggestionClickInProgress = false;
            }
        }

        private void InfoTab_ObjectnameCommit_Button_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                TryCommitObjectNameText(true, true);
            }
            finally
            {
                _objectNameSaveButtonClickInProgress = false;
            }
        }

        public override void SignalNamelistAboutToUpdate()
        {
            CurrentObjectNameIndex = GetPendingObjectNameIndex();
            if (CurrentLoadedEntry is ImportEntry)
            {
                _pendingImportClassNameIndex = GetPendingImportNameIndex(HEADER_OFFSET_IMP_IDXCLASSNAME);
                _pendingImportPackageFileNameIndex = GetPendingImportNameIndex(HEADER_OFFSET_IMP_IDXPACKAGEFILE);
            }
            else
            {
                _pendingImportClassNameIndex = -1;
                _pendingImportPackageFileNameIndex = -1;
            }
        }

        public override void SignalNamelistChanged()
        {
            if (CurrentLoadedEntry?.FileRef == null)
            {
                return;
            }

            bool wasLoading = loadingNewData;
            loadingNewData = true;
            try
            {
                if (_fallbackNamesPackage == CurrentLoadedEntry.FileRef && _fallbackNamesList != null)
                {
                    RebuildFallbackNamesList(CurrentLoadedEntry.FileRef);
                }

                if (CurrentObjectNameIndex >= 0)
                {
                    SetDisplayedObjectNames(CurrentObjectNameIndex);
                }

                if (CurrentLoadedEntry is ImportEntry importEntry)
                {
                    int impClassIndex = _pendingImportClassNameIndex >= 0
                        ? _pendingImportClassNameIndex
                        : importEntry.FileRef.findName(importEntry.ClassName);
                    int packageFileIndex = _pendingImportPackageFileNameIndex >= 0
                        ? _pendingImportPackageFileNameIndex
                        : importEntry.FileRef.findName(importEntry.PackageFile);

                    InfoTab_ImpClass_ComboBox.SelectedIndex = impClassIndex;
                    InfoTab_PackageFile_ComboBox.SelectedIndex = packageFileIndex;
                }

                UpdateAllEntryDisplayTexts();
                OnPropertyChanged(nameof(CurrentLoadedEntry));
            }
            finally
            {
                loadingNewData = wasLoading;
            }
        }

        public override void Dispose()
        {
            _isDisposed = true;
            IsObjectNameSuggestionsOpen = false;
            ResetInteractionFlags();
            DetachHostWindowEvents();

            if (headerByteProvider != null)
            {
                headerByteProvider.Changed -= InfoTab_Header_ByteProvider_InternalChanged;
                headerByteProvider.Clear();
                headerByteProvider = null;
            }

            if (Header_Hexbox != null)
            {
                Header_Hexbox.SelectionStartChanged -= hb1_SelectionChanged;
                Header_Hexbox.SelectionLengthChanged -= hb1_SelectionChanged;
                Header_Hexbox.ByteProvider = null;
                Header_Hexbox = null;
            }

            ObjectNameSuggestions.ClearEx();
            ClearFallbackNamesList();

            InfoTab_Flags_ComboBox.ItemsSource = null;
            InfoTab_ExportFlags_ComboBox.ItemsSource = null;
            InfoTab_PackageFlags_ComboBox.ItemsSource = null;

            OriginalHeader = null;
            _currentLoadedEntry = null;
            CurrentLoadedExport = null;
        }

        /// <summary>
        /// This class is used when stuffing into the list. It makes "0" searchable by having the UIndex property.
        /// </summary>
        internal class ZeroUIndexClassEntry
        {
            public static readonly ZeroUIndexClassEntry Instance = new();

            private ZeroUIndexClassEntry() { }

            public override string ToString() => "0: Class";

            public int UIndex => 0;
        }

        private ReadOnlySpan<byte> GetHeaderBytes() => headerByteProvider != null ? headerByteProvider.Span : ReadOnlySpan<byte>.Empty;

        private void GoToExportClass_Clicked(object sender, MouseButtonEventArgs e)
        {
            if (CurrentLoadedEntry is not ExportEntry exportEntry)
            {
                return;
            }

            ReadOnlySpan<byte> header = GetHeaderBytes();
            if (header.Length >= HEADER_OFFSET_EXP_IDXCLASS + 4)
            {
                int uindex = EndianReader.ToInt32(header, HEADER_OFFSET_EXP_IDXCLASS, exportEntry.FileRef.Endian);
                GoToEntryUIndex(uindex);
            }
        }

        private void GoToSuperclass_Clicked(object sender, MouseButtonEventArgs e)
        {
            if (CurrentLoadedEntry is not ExportEntry exportEntry)
            {
                return;
            }

            ReadOnlySpan<byte> header = GetHeaderBytes();
            if (header.Length >= HEADER_OFFSET_EXP_IDXSUPERCLASS + 4)
            {
                int uindex = EndianReader.ToInt32(header, HEADER_OFFSET_EXP_IDXSUPERCLASS, exportEntry.FileRef.Endian);
                GoToEntryUIndex(uindex);
            }
        }

        private void GoToArchetype_Clicked(object sender, MouseButtonEventArgs e)
        {
            if (CurrentLoadedEntry is not ExportEntry exportEntry)
            {
                return;
            }

            ReadOnlySpan<byte> header = GetHeaderBytes();
            if (header.Length >= HEADER_OFFSET_EXP_IDXARCHETYPE + 4)
            {
                int uindex = EndianReader.ToInt32(header, HEADER_OFFSET_EXP_IDXARCHETYPE, exportEntry.FileRef.Endian);
                GoToEntryUIndex(uindex);
            }
        }

        private void GoToEntryUIndex(int uIndex)
        {
            if (CurrentLoadedEntry?.FileRef == null || uIndex == 0)
            {
                return;
            }

            if (CurrentLoadedEntry.FileRef.TryGetEntry(uIndex, out IEntry entry))
            {
                if (entry is ExportEntry exp)
                {
                    if (Window.GetWindow(this) is PackageEditorWindow pe)
                    {
                        pe.GoToNumber(exp.UIndex);
                    }
                }
                else if (entry is ImportEntry imp)
                {
                    string resolvedFilePath = null;
                    int resolvedUIndex = 0;
                    using (var packageCache = new PackageCache())
                    {
                        if (EntryImporter.ResolveImport(imp, packageCache) is ExportEntry resolved)
                        {
                            resolvedFilePath = resolved.FileRef.FilePath;
                            resolvedUIndex = resolved.UIndex;
                        }
                    }

                    if (!string.IsNullOrEmpty(resolvedFilePath) && resolvedUIndex != 0)
                    {
                        var p = new PackageEditorWindow();
                        p.Show();
                        p.LoadFile(resolvedFilePath, resolvedUIndex);
                        p.Activate(); // bring to front
                    }
                }
            }
        }

        private void InfoTab_PackageFlags_ComboBox_GotFocus(object sender, RoutedEventArgs e)
        {
            if (CurrentLoadedEntry is ExportEntry exportEntry
                && headerByteProvider != null
                && TryGetExportDynamicOffsets(exportEntry, headerByteProvider.Span, out _, out _, out _, out int packageFlagsOffset)
                && packageFlagsOffset >= 0)
            {
                _packageFlagsOffset = packageFlagsOffset;
                SelectHeaderRange(packageFlagsOffset, 4);
            }
        }

        /// <summary>
        /// Handler for when the packageflags combobox item changes value.
        /// Uses the dynamically computed PackageFlags offset (accounting for GenerationNetObjectCount)
        /// and preserves undocumented bits.
        /// </summary>
        private void InfoTab_PackageFlags_ComboBox_ItemSelectionChanged(object sender, ItemSelectionChangedEventArgs e)
        {
            if (loadingNewData
                || CurrentLoadedEntry is not ExportEntry exportEntry
                || headerByteProvider == null
                || e.Item is not EPackageFlags toggledFlag
                || !TryGetExportDynamicOffsets(exportEntry, headerByteProvider.Span, out _, out _, out _, out int packageFlagsOffset)
                || packageFlagsOffset < 0)
            {
                return;
            }

            _packageFlagsOffset = packageFlagsOffset;
            uint currentFlags = EndianReader.ToUInt32(headerByteProvider.Span, packageFlagsOffset, exportEntry.FileRef.Endian);
            uint updatedFlags = e.IsSelected
                ? currentFlags | (uint)toggledFlag
                : currentFlags & ~(uint)toggledFlag;

            if (TryWriteHeaderUInt32(packageFlagsOffset, updatedFlags))
            {
                Header_Hexbox?.Refresh();
            }
        }
    }
}
