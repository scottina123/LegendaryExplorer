using ClosedXML.Excel;
using LegendaryExplorer.Dialogs;
using LegendaryExplorer.Misc;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorer.Tools.LevelEditor;
using LegendaryExplorer.Tools.TlkManagerNS;
using LegendaryExplorer.UnrealExtensions;
using LegendaryExplorer.UserControls.SharedToolControls;
using LegendaryExplorer.UserControls.SharedToolControls.Curves;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Gammtek.Extensions;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using Microsoft.Win32;
using Microsoft.WindowsAPICodePack.Dialogs;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Xml.Linq;
using LegendaryExplorer.UserControls.ExportLoaderControls.Soundpanel;
using Point = System.Windows.Point;
using MessageBox = LegendaryExplorer.SharedUI.ThemedMessageBox;

namespace LegendaryExplorer.UserControls.ExportLoaderControls
{
    /// <summary>
    /// Interaction logic for FaceFXAnimSetEditorControl.xaml
    /// </summary>
    public partial class FaceFXAnimSetEditorControl : ExportLoaderControl
    {
        public class FaceFXEditorTreeNode
        {
            /// <summary>
            /// Text to show
            /// </summary>
            public string Header { get; set; }

            /// <summary>
            /// Delegate to invoke on double click
            /// </summary>
            public Action DoubleClickAction { get; set; }
        }

        public ObservableCollectionExtended<FaceFXEditorTreeNode> TreeNodes { get; } = new();

        #region Single Line Mode
        public bool SingleLineMode
        {
            get => (bool)GetValue(SingleLineModeProperty);
            set => SetValue(SingleLineModeProperty, value);
        }
        public static readonly DependencyProperty SingleLineModeProperty = DependencyProperty.Register(
            nameof(SingleLineMode), typeof(bool), typeof(FaceFXAnimSetEditorControl), new PropertyMetadata(default(bool), SingleLineModeChanged));

        private static void SingleLineModeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is FaceFXAnimSetEditorControl editor)
            {
                if ((bool)e.NewValue)
                {
                    editor.linesColumnDef.Width = new GridLength(0);
                    editor.linesSplitterColumnDef.Width = new GridLength(0);
                    editor.lineTextRowDef.Height = new GridLength(0);
                }
                else
                {
                    editor.linesColumnDef.Width = new GridLength(310);
                    editor.linesSplitterColumnDef.Width = new GridLength(5);
                    editor.lineTextRowDef.Height = new GridLength(40);
                }
            }
        }
        #endregion

        public FaceFXAnimSetEditorControl() : base("FaceFXAnimSetEditor")
        {
            InitializeComponent();
            DataContext = this;
            LinesView = CollectionViewSource.GetDefaultView(Lines);
            LinesView.Filter = FilterLine;
            AnimationsView = CollectionViewSource.GetDefaultView(Animations);
            AnimationsView.Filter = FilterAnimation;
            AddKeyWithZeroWeightCommand = new GenericCommand(() => graph.AddKeyAtZero_MousePosition());
        }

        public IFaceFXBinary FaceFX;

        /// <summary>
        /// The FaceFXAsset (face graph actor) used to drive the animation preview.
        /// </summary>
        private FaceFXAsset _fxActorForPreview;

        private static readonly string[] LE3PreviewFxAssetPackages =
        [
            "BIOG_FaceFX_Assets.pcc",
            "BioH_Nyreen_00.pcc"
        ];

        private string _previewFxAssetLabel = "(none)";
        public string PreviewFxAssetLabel
        {
            get => _previewFxAssetLabel;
            set => SetProperty(ref _previewFxAssetLabel, value);
        }

        private string _previewSkelMeshLabel = "(none)";
        public string PreviewSkelMeshLabel
        {
            get => _previewSkelMeshLabel;
            set => SetProperty(ref _previewSkelMeshLabel, value);
        }

        public ObservableCollectionExtended<FaceFXLineEntry> Lines { get; } = new();
        public ICollectionView LinesView { get; }

        private string _lineFilterText;
        public string LineFilterText
        {
            get => _lineFilterText;
            set
            {
                if (SetProperty(ref _lineFilterText, value))
                {
                    LinesView.Refresh();
                }
            }
        }

        FaceFXLineEntry _selectedLineEntry;

        public FaceFXLineEntry SelectedLineEntry
        {
            get => _selectedLineEntry;
            set
            {
                if (SetProperty(ref _selectedLineEntry, value) && _selectedLineEntry != null)
                {
                    SelectedLineEntry.UpdateLength();
                    UpdateAnimListBox();
                    UpdateAudioPlayer();
                    UpdateAnimationPreview();
                    UpdateTreeItems(FaceFX, SelectedLineEntry.Line);
                }
            }
        }

        private void UpdateAudioPlayer()
        {
            if (SelectedLineEntry == null)
            {
                audioPlayer.StopPlaying();
                audioPlayer.UnloadExport();
                return;
            }
            // Find voice line in file
            if (CurrentLoadedExport.Game.IsGame2() || CurrentLoadedExport.Game.IsGame3())
            {
                var audioExport = FindVoiceStreamFromExport(SelectedLineEntry);
                if (audioExport != null)
                {
                    audioPlayer.LoadExport(audioExport);
                }
            }
            else if (CurrentLoadedExport.Game.IsGame1())
            {
                // I'm not entirely sure how we would load this given that it's in an ISB and we don't really know how they're linked...
            }
        }

        public FaceFXLine SelectedLine => SelectedLineEntry?.Line;

        /// <summary>
        /// The extra playhead position line in the curve graph
        /// </summary>
        private readonly ExtraCurveGraphLine PlayheadPositionLine = new() { LabelOffset = 15, Color = new SolidColorBrush(Colors.Aqua) };

        public ObservableCollectionExtended<Animation> Animations { get; } = [];
        public ICollectionView AnimationsView { get; }

        private string _animationFilterText;
        public string AnimationFilterText
        {
            get => _animationFilterText;
            set
            {
                if (SetProperty(ref _animationFilterText, value))
                {
                    AnimationsView.Refresh();
                }
            }
        }

        Animation _selectedAnimation;
        public Animation SelectedAnimation
        {
            get => _selectedAnimation;
            set => SetProperty(ref _selectedAnimation, value);
        }

        Animation _referenceAnimation;
        public Animation ReferenceAnimation
        {
            get => _referenceAnimation;
            set
            {
                if (_referenceAnimation != null) _referenceAnimation.IsReferenceAnim = false;
                SetProperty(ref _referenceAnimation, value);
                if (_referenceAnimation != null) _referenceAnimation.IsReferenceAnim = true;
                graph.ComparisonCurve = _referenceAnimation?.ToCurve(SaveChanges);
                graph.Paint();
            }
        }

        public ICommand AddKeyWithZeroWeightCommand { get; set; }
        #region ExportLoaderControl

        public override bool CanParse(ExportEntry exportEntry) => (exportEntry.ClassName == "FaceFXAnimSet" || (exportEntry.ClassName == "FaceFXAsset" && exportEntry.Game != MEGame.ME2)) && !exportEntry.IsDefaultObject;

        public override void LoadExport(ExportEntry exportEntry)
        {
            if (CurrentLoadedExport != exportEntry || !IsKeyboardFocusWithin)
            {
                bool reloadingCurrentExport = CurrentLoadedExport == exportEntry;
                string selectedLineName = reloadingCurrentExport ? SelectedLine?.NameAsString : null;
                int selectedLineIndex = reloadingCurrentExport ? Lines.IndexOf(SelectedLineEntry) : -1;
                bool samePackage = CurrentLoadedExport?.FileRef == exportEntry.FileRef;
                if (!samePackage)
                {
                    // Discard manual preview selections from the previous file
                    _fxActorForPreview = null;
                    animPreview?.Clear();
                    PreviewFxAssetLabel = "(none)";
                    PreviewSkelMeshLabel = "(none)";
                }

                // UnloadExport clears _fxActorForPreview; save manual selections so they survive it
                var savedFxActor = _fxActorForPreview;
                var savedFxAssetLabel = PreviewFxAssetLabel;
                var savedSkelMeshLabel = PreviewSkelMeshLabel;

                UnloadExport();

                _fxActorForPreview = savedFxActor;
                PreviewFxAssetLabel = savedFxAssetLabel;
                PreviewSkelMeshLabel = savedSkelMeshLabel;

                CurrentLoadedExport = exportEntry;
                LoadFaceFXAnimset();

                if (selectedLineName != null)
                {
                    var selectedLine = Lines.FirstOrDefault(line => line.Line.NameAsString == selectedLineName)
                                       ?? Lines.ElementAtOrDefault(selectedLineIndex);
                    if (selectedLine != null)
                    {
                        SelectedLineEntry = selectedLine;
                        linesListBox.ScrollIntoView(selectedLine);
                    }
                }
            }
        }

        public override void UnloadExport()
        {
            audioPlayer?.StopPlaying();
            audioPlayer?.UnloadExport();
            animPreview?.ClearAnimation();
            CurrentLoadedExport = null;
            FaceFX = null;
            _fxActorForPreview = null;
            Lines.Clear();
            Animations.Clear();
            TreeNodes.ClearEx();
            graph.Clear();
        }

        private bool FilterAnimation(object item)
        {
            if (item is not Animation animation)
            {
                return false;
            }

            return string.IsNullOrWhiteSpace(AnimationFilterText)
                   || animation.Name.Contains(AnimationFilterText, StringComparison.OrdinalIgnoreCase);
        }

        private bool FilterLine(object item)
        {
            if (item is not FaceFXLineEntry line)
            {
                return false;
            }

            return string.IsNullOrWhiteSpace(LineFilterText)
                   || line.TLKID.ToString(CultureInfo.InvariantCulture).Contains(LineFilterText, StringComparison.OrdinalIgnoreCase)
                   || line.Line.ID.Contains(LineFilterText, StringComparison.OrdinalIgnoreCase)
                   || line.TLKString?.Contains(LineFilterText, StringComparison.OrdinalIgnoreCase) == true;
        }

        private void LineSearchBox_OnTextChanged(SharedUI.Controls.SearchBox sender, string newText)
        {
            LineFilterText = newText?.Trim();
        }

        private void AnimationSearchBox_OnTextChanged(SharedUI.Controls.SearchBox sender, string newText)
        {
            AnimationFilterText = newText?.Trim();
        }

        public override void PopOut()
        {
            if (CurrentLoadedExport != null)
            {
                ExportLoaderHostedWindow elhw = new ExportLoaderHostedWindow(new FaceFXAnimSetEditorControl(), CurrentLoadedExport)
                {
                    Title = $"{CurrentLoadedExport.UIndex} {CurrentLoadedExport.InstancedFullPath} - {Pcc.FilePath}"
                };
                elhw.Show();
            }
        }

        public override void Dispose()
        {
            UnloadExport();
            graph.Dispose();
            audioPlayer?.Dispose();
            animPreview?.Dispose();
        }

        #endregion

        private void BrowseFxAsset_Click(object sender, RoutedEventArgs e) =>
            PickPreviewAsset("FaceFxAsset for the animation preview", AssetKind.FaceFXAsset, (export, label) =>
            {
                _fxActorForPreview = export.GetBinaryData<FaceFXAsset>();
                PreviewFxAssetLabel = label;
                UpdateAnimationPreview();
            });

        private static bool IsPreviewFxAssetPackage(IMEPackage package) =>
            package.Game != MEGame.LE3
            || LE3PreviewFxAssetPackages.Contains(Path.GetFileName(package.FilePath), StringComparer.OrdinalIgnoreCase);

        private void BrowseLE3FxAsset(Window owner)
        {
            try
            {
                using var cache = new PackageCache { AlwaysOpenFromDisk = false };
                var gameFiles = MELoadedFiles.GetFilesLoadedInGame(MEGame.LE3);
                var candidates = new List<ExportEntry>();
                string currentDirectory = Path.GetDirectoryName(Pcc.FilePath);
                foreach (string packageName in LE3PreviewFxAssetPackages)
                {
                    IMEPackage package;
                    if (packageName.Equals(Path.GetFileName(Pcc.FilePath), StringComparison.OrdinalIgnoreCase))
                    {
                        package = Pcc;
                    }
                    else
                    {
                        // Include DLC packages such as Nyreen's, respecting the game's mount order.
                        if (!gameFiles.TryGetValue(packageName, out string packagePath) || !File.Exists(packagePath))
                        {
                            packagePath = string.IsNullOrEmpty(currentDirectory)
                                ? null : Path.Combine(currentDirectory, packageName);
                        }
                        package = cache.GetCachedPackage(packagePath);
                    }

                    if (package?.Game == MEGame.LE3)
                    {
                        candidates.AddRange(package.Exports.Where(export =>
                            export.ClassName == "FaceFXAsset" && !export.IsDefaultObject));
                    }
                }

                if (candidates.Count == 0)
                {
                    MessageBox.Show(owner,
                        "No LE3 FaceFX assets were found in BIOG_FaceFX_Assets.pcc or BioH_Nyreen_00.pcc. "
                        + "Check the configured LE3 game path or place these packages beside the current file.",
                        "Select FaceFX Asset");
                    return;
                }

                var selected = EntrySelector.GetItem(owner,
                    candidates.OrderBy(export => export.InstancedFullPath, StringComparer.OrdinalIgnoreCase),
                    "Select a FaceFX asset from BIOG_FaceFX_Assets.pcc or BioH_Nyreen_00.pcc");
                if (selected != null)
                {
                    _fxActorForPreview = selected.GetBinaryData<FaceFXAsset>();
                    PreviewFxAssetLabel = $"{Path.GetFileName(selected.FileRef.FilePath)}: {selected.ObjectNameString}";
                    UpdateAnimationPreview();
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(owner, $"Could not load LE3 FaceFX assets: {ex.Message}",
                    "Select FaceFX Asset");
            }
        }

        private void BrowseSkelMesh_Click(object sender, RoutedEventArgs e)
        {
            //with a FaceFxAsset, only meshes with at least as many bones as it drives: that rules out props cheaply, without opening them
            int bones = _fxActorForPreview is null ? 0 : BonesDriven(_fxActorForPreview);
            PickPreviewAsset(bones > 0 ? $"Head mesh for {PreviewFxAssetLabel} (at least {bones} bones)" : "Head mesh for the animation preview",
                AssetKind.SkeletalMesh, (export, label) =>
                {
                    animPreview?.LoadSkeletalMesh(export);
                    PreviewSkelMeshLabel = label;
                    UpdateAnimationPreview();
                }, bones > 0 ? choice => HasEnoughBones(choice, bones) : null);
        }

        /// <summary>How many bones a FaceFxAsset's animations drive (its reference bones), which the mesh they're played on has to have</summary>
        internal static int BonesDriven(FaceFXAsset fxAsset) => fxAsset.RefBones?.Select(b => b.RefBone.BoneName).Distinct().Count() ?? 0;

        /// <summary>
        /// Whether a skeletal mesh choice may have <paramref name="bones"/> bones, as far as the asset database knows: one it has no record of is kept
        /// </summary>
        internal static bool HasEnoughBones(AssetChoice choice, int bones) => choice.Indexed?.BoneCount is not { } count || count >= bones;

        //the games whose missing or outdated asset database the user declined to rebuild, which pickers don't ask about again
        private readonly HashSet<MEGame> declinedAssetDatabasePrompts = [];

        /// <summary>
        /// Picks an asset of the kind for the animation preview with the asset picker, from this file, its non-localized file (listed next), or anywhere in
        /// its game, then reads it with <paramref name="read"/>, given the export and a label for it. Another file's is read from that file, which is open
        /// only while it's read
        /// </summary>
        private void PickPreviewAsset(string title, AssetKind kind, Action<ExportEntry, string> read, Func<AssetChoice, bool> filter = null)
        {
            if (Pcc is null) return;
            var reference = AssetPickerWindow.Pick(Window.GetWindow(this), declinedAssetDatabasePrompts,
                new AssetPickRequest(title, Pcc, kind) { OnlyRead = true, RelatedFile = NonLocalizedFile(Pcc.FilePath, Pcc.Game), Filter = filter }, chosen => chosen);
            if (reference is null) return;
            using var cache = new PackageCache();
            var export = reference.Find(cache) switch
            {
                ExportEntry found => found,
                ImportEntry import => EntryImporter.ResolveImport(import, cache),
                _ => null
            };
            if (export is null)
            {
                MessageBox.Show(Window.GetWindow(this), $"{reference.Description} couldn't be found.", "Animation preview", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            read(export, reference.Description);
        }

        /// <summary>
        /// The non-localized file of a localized one (Name_LOC_INT.pcc's Name.pcc), which has the FaceFX assets and meshes its lines are played on. For
        /// the copy the game loads, the one the game loads with it; for any other copy (a mod's working copy, or one a DLC overrides), the one beside it,
        /// else the one the game loads. Null for a file that isn't localized, or if there's none
        /// </summary>
        internal static string NonLocalizedFile(string filePath, MEGame game)
        {
            if (filePath is null || LocalizedFileName().Match(Path.GetFileNameWithoutExtension(filePath)) is not { Success: true } match) return null;
            string fileName = match.Groups[1].Value + Path.GetExtension(filePath);
            var loaded = MELoadedFiles.GetFilesLoadedInGame(game);
            bool isMounted = loaded.TryGetValue(Path.GetFileName(filePath), out string mountedLocalized)
                && string.Equals(Path.GetFullPath(mountedLocalized), Path.GetFullPath(filePath), StringComparison.OrdinalIgnoreCase);
            bool hasMounted = loaded.TryGetValue(fileName, out string mounted);
            if (isMounted && hasMounted) return mounted;
            string beside = Path.Combine(Path.GetDirectoryName(filePath)!, fileName);
            return File.Exists(beside) ? beside : hasMounted ? mounted : null;
        }

        [GeneratedRegex(@"^(.+)_LOC_[A-Z]{3}$", RegexOptions.IgnoreCase)]
        private static partial Regex LocalizedFileName();

        private void LoadFaceFXAnimset()
        {
            Lines.Clear();
            switch (CurrentLoadedExport.ClassName)
            {
                case "FaceFXAnimSet":
                    FaceFX = new FaceFXAnimSetHandler(CurrentLoadedExport);
                    // Auto-detect only if no manual selection is active.
                    if (_fxActorForPreview == null && IsPreviewFxAssetPackage(CurrentLoadedExport.FileRef))
                    {
                        var fxAssetExport = CurrentLoadedExport.FileRef.Exports
                            .FirstOrDefault(exp => exp.ClassName == "FaceFXAsset" && !exp.IsDefaultObject);
                        if (fxAssetExport != null)
                        {
                            _fxActorForPreview = fxAssetExport.GetBinaryData<FaceFXAsset>();
                            PreviewFxAssetLabel = fxAssetExport.ObjectNameString;
                        }
                    }
                    break;
                case "FaceFXAsset":
                    FaceFX = new FaceFXAssetHandler(CurrentLoadedExport);
                    // LE3 preview rigs must come from one of the designated asset packages.
                    if (IsPreviewFxAssetPackage(CurrentLoadedExport.FileRef))
                    {
                        _fxActorForPreview = (FaceFXAsset)FaceFX.Binary;
                        PreviewFxAssetLabel = CurrentLoadedExport.ObjectNameString;
                    }
                    break;
            }

            // Auto-detect SkeletalMesh only if no external mesh was manually picked.
            if (animPreview?.CurrentMesh == null)
            {
                // LE3 meshes must be selected from the bundled LE3Morphs package.
                var skelMeshExport = CurrentLoadedExport.Game == MEGame.LE3 ? null
                    : CurrentLoadedExport.FileRef.Exports
                        .FirstOrDefault(exp => exp.ClassName == "SkeletalMesh" && exp.ObjectNameString.Contains("HED"));
                if (skelMeshExport != null)
                {
                    animPreview?.LoadSkeletalMesh(skelMeshExport);
                    PreviewSkelMeshLabel = skelMeshExport.ObjectNameString;
                }
                else
                {
                    animPreview?.Clear();
                    PreviewSkelMeshLabel = "(none)";
                }
            }

            foreach (var faceFXLine in FaceFX.Lines)
            {
                var LineEntry = new FaceFXLineEntry(faceFXLine);
                var idStr = LineEntry.Line.ID;
                var voPos = idStr.IndexOf("VO_", StringComparison.Ordinal);
                bool isFemale = idStr.EndsWith("_F") || LineEntry.Line.NameAsString.EndsWith("_F");
                if (voPos > 0)
                {
                    // Cut off the start of the string
                    idStr = idStr.Substring(voPos + 3);

                    idStr = idStr.TrimEnd('M', 'F').TrimEnd('_'); // strips trailing gender indicator (M/F) and separator
                }
                LineEntry.IsMale = !isFemale;
                if (int.TryParse(idStr, out int tlkID))
                {
                    LineEntry.TLKString = TLKManagerWPF.GlobalFindStrRefbyID(tlkID, Pcc);
                    LineEntry.TLKID = tlkID;
                }
                Lines.Add(LineEntry);
            }
            graph.Clear();
        }

        private ExportEntry FindVoiceStreamFromExport(FaceFXLineEntry selectedLine)
        {
            return FindVoiceStreamFromExport(CurrentLoadedExport, selectedLine);
        }

        private void animationListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            RefreshAnimationGraph();
        }

        private void RefreshAnimationGraph()
        {
            graph.SelectedCurve = SelectedAnimation?.ToCurve(SaveChanges) ?? new Curve();
            graph.Paint(true);
        }

        private void UpdateAnimListBox()
        {
            if (SelectedLine is null)
            {
                return;
            }
            List<CurvePoint> points = SelectedLine.Points.Select(p => new CurvePoint(p.time, p.weight, p.inTangent, p.leaveTangent)).ToList();

            Animations.Clear();
            SelectedAnimation = null;
            int pos = 0;
            for (int i = 0; i < SelectedLine.AnimationNames.Count; i++)
            {
                int animLength = SelectedLine.NumKeys[i];
                Animations.Add(new Animation
                {
                    Name = FaceFX.Names[SelectedLine.AnimationNames[i]],
                    Points = new LinkedList<CurvePoint>(points.Skip(pos).Take(animLength))
                });
                pos += animLength;
            }
            graph.Clear();
        }

        public void SaveChanges()
        {
            if (SelectedLine != null && animationListBox.ItemsSource != null)
            {
                var curvePoints = new List<CurvePoint>();
                var numKeys = new List<int>();
                var animationNames = new List<int>();
                foreach (Animation anim in Animations)
                {
                    animationNames.Add(FaceFX.Names.FindOrAdd(anim.Name));
                    curvePoints.AddRange(anim.Points);
                    numKeys.Add(anim.Points.Count);
                }
                SelectedLine.AnimationNames = animationNames;
                SelectedLine.Points = curvePoints.Select(x => new FaceFXControlPoint
                {
                    time = x.InVal,
                    weight = x.OutVal,
                    inTangent = x.ArriveTangent,
                    leaveTangent = x.LeaveTangent
                }).ToList();
                SelectedLine.NumKeys = numKeys;
                SelectedLineEntry.UpdateLength();
            }
            CurrentLoadedExport?.WriteBinary(FaceFX.Binary);
        }

        public void SelectLineByName(string name)
        {
            if (FaceFX != null)
            {
                foreach (var line in Lines)
                {
                    if (line.Line.NameAsString == name)
                    {
                        SelectedLineEntry = line;
                        linesListBox.ScrollIntoView(line);
                        break;
                    }
                }
            }
        }

        private Point dragStart;
        private bool dragEnabled;

        #region Line dragging
        private struct FaceFXLineDragDropObject
        {
            public FaceFXLine line;
            public string[] sourceNames;
            public string fromExport;
            public string sourceFilePath;
            public string sourceRootPath;
            public string sourceEventPath;
        }

        private void linesListBox_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            dragEnabled = false;
        }

        private void LineContextMenu_OnOpened(object sender, RoutedEventArgs e)
        {
            if (sender is ContextMenu { PlacementTarget: FrameworkElement { DataContext: FaceFXLineEntry lineEntry } })
            {
                SelectedLineEntry = lineEntry;
            }
        }

        private void linesListBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            dragStart = e.GetPosition(linesListBox);
            dragEnabled = true;
        }

        private void linesListBox_MouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton == MouseButtonState.Pressed && !dragStart.Equals(new Point(0, 0)) && dragEnabled)
            {
                Vector diff = dragStart - e.GetPosition(linesListBox);
                if (Math.Abs(diff.X) > SystemParameters.MinimumHorizontalDragDistance || Math.Abs(diff.Y) > SystemParameters.MinimumVerticalDragDistance)
                {
                    dragStart = new Point(0, 0);
                    if (!(e.OriginalSource is ScrollViewer) && SelectedLine != null)
                    {
                        FaceFXLine d = SelectedLine.Clone();
                        var sourceEvent = GetReferencedSoundCueForLine(SelectedLine);
                        var dragDropObject = new FaceFXLineDragDropObject
                        {
                            line = d,
                            sourceNames = FaceFX.Names.ToArray(),
                            fromExport = CurrentLoadedExport.InstancedFullPath,
                            sourceFilePath = Pcc?.FilePath,
                            sourceRootPath = CurrentLoadedExport.ParentInstancedFullPath,
                            sourceEventPath = sourceEvent?.InstancedFullPath
                        };
                        DragDrop.DoDragDrop(linesListBox, new DataObject("FaceFXLine", dragDropObject), DragDropEffects.Copy);
                    }
                }
            }
        }

        private void linesListBox_DragEnter(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent("FaceFXLine"))
            {
                e.Effects = DragDropEffects.Copy;
                e.Handled = true;
            }
        }

        private void linesListBox_Drop(object sender, DragEventArgs e)
        {
            Window.GetWindow(this).RestoreAndBringToFront();
            if (e.Data.GetDataPresent("FaceFXLine") && e.Data.GetData("FaceFXLine") is FaceFXLineDragDropObject d)
            {
                if (CurrentLoadedExport == null || (d.fromExport == CurrentLoadedExport.InstancedFullPath && d.sourceFilePath == Pcc?.FilePath)) return;

                string[] sourceNames = d.sourceNames;
                FaceFXLineEntry lineEntry = new FaceFXLineEntry(d.line);
                lineEntry.Line.NameIndex = FaceFX.Names.FindOrAdd(sourceNames[lineEntry.Line.NameIndex]);
                if (FaceFX.Binary is FaceFXAnimSet animSet) animSet.FixNodeTable();
                lineEntry.Line.AnimationNames = lineEntry.Line.AnimationNames.Select(idx => FaceFX.Names.FindOrAdd(sourceNames[idx])).ToList();
                lineEntry.Line.Index = FaceFX.Lines.Count;

                var clonedEvent = CloneDraggedLineAudio(d);
                if (clonedEvent != null)
                {
                    lineEntry.Line.Path = clonedEvent.InstancedFullPath;
                    SetReferencedSoundCueForLine(lineEntry.Line.Index, clonedEvent);
                }
                else if (!string.IsNullOrWhiteSpace(lineEntry.Line.Path))
                {
                    lineEntry.Line.Path = RebaseInstancedPath(lineEntry.Line.Path, d.sourceRootPath, CurrentLoadedExport.ParentInstancedFullPath);
                }

                FaceFX.Lines.Add(lineEntry.Line);

                if (int.TryParse(lineEntry.Line.ID, out int tlkID))
                {
                    lineEntry.TLKString = TLKManagerWPF.GlobalFindStrRefbyID(tlkID, Pcc);
                }

                Lines.Add(lineEntry);
                AutoIndexLines();
            }
        }

        private ExportEntry GetReferencedSoundCueForLine(FaceFXLine line)
        {
            if (CurrentLoadedExport == null || line == null)
            {
                return null;
            }

            var referencedSoundCues = CurrentLoadedExport.GetProperty<ArrayProperty<ObjectProperty>>("ReferencedSoundCues");
            if (referencedSoundCues != null && line.Index >= 0 && line.Index < referencedSoundCues.Count)
            {
                int referencedUIndex = referencedSoundCues[line.Index].Value;
                if (Pcc.IsUExport(referencedUIndex))
                {
                    return Pcc.GetUExport(referencedUIndex);
                }
            }

            return string.IsNullOrWhiteSpace(line.Path) ? null : Pcc.FindExport(line.Path);
        }

        private void SetReferencedSoundCueForLine(int lineIndex, ExportEntry wwiseEvent)
        {
            if (CurrentLoadedExport == null || lineIndex < 0)
            {
                return;
            }

            var props = CurrentLoadedExport.GetProperties();
            var referencedSoundCues = props.GetProp<ArrayProperty<ObjectProperty>>("ReferencedSoundCues")
                                      ?? new ArrayProperty<ObjectProperty>("ReferencedSoundCues");

            while (referencedSoundCues.Count <= lineIndex)
            {
                referencedSoundCues.Add(new ObjectProperty(0));
            }

            referencedSoundCues[lineIndex] = new ObjectProperty(wwiseEvent?.UIndex ?? 0);
            props.AddOrReplaceProp(referencedSoundCues);
            CurrentLoadedExport.WriteProperties(props);
        }

        private ExportEntry CloneDraggedLineAudio(FaceFXLineDragDropObject draggedLine)
        {
            if (CurrentLoadedExport == null || Pcc == null || string.IsNullOrWhiteSpace(draggedLine.sourceEventPath))
            {
                return null;
            }

            using var sourcePackage = string.Equals(draggedLine.sourceFilePath, Pcc.FilePath, StringComparison.OrdinalIgnoreCase)
                ? null
                : MEPackageHandler.OpenMEPackage(draggedLine.sourceFilePath);

            var sourcePcc = sourcePackage ?? Pcc;
            var sourceEvent = sourcePcc.FindExport(draggedLine.sourceEventPath);
            if (sourceEvent?.ClassName != "WwiseEvent")
            {
                return null;
            }

            var sourceRoot = string.IsNullOrWhiteSpace(draggedLine.sourceRootPath) ? null : sourcePcc.FindEntry(draggedLine.sourceRootPath);
            var targetRoot = CurrentLoadedExport.Parent;
            var clonedStreams = new Dictionary<int, ExportEntry>();

            foreach (var sourceStream in GetWwiseStreamsForEvent(sourcePcc, sourceEvent))
            {
                var targetStreamParent = CreateEquivalentPackagePath(sourceStream.Parent, sourceRoot, targetRoot);
                var clonedStream = EnsureClonedExport(sourcePcc, sourceStream, targetStreamParent);
                clonedStreams[sourceStream.UIndex] = clonedStream;
            }

            var targetEventParent = CreateEquivalentPackagePath(sourceEvent.Parent, sourceRoot, targetRoot);
            var clonedEvent = EnsureClonedExport(sourcePcc, sourceEvent, targetEventParent);
            UpdateWwiseEventReferences(sourcePcc, clonedEvent, clonedStreams, sourceRoot, targetRoot);
            return clonedEvent;
        }

        private static List<ExportEntry> GetWwiseStreamsForEvent(IMEPackage sourcePcc, ExportEntry wwiseEventExport)
        {
            var streams = new List<ExportEntry>();
            var seenStreams = new HashSet<int>();
            var wwiseEvent = ObjectBinary.From<WwiseEvent>(wwiseEventExport);

            if (wwiseEvent.Links != null)
            {
                foreach (var link in wwiseEvent.Links)
                {
                    foreach (int streamUIndex in link.WwiseStreams)
                    {
                        if (sourcePcc.IsUExport(streamUIndex) && seenStreams.Add(streamUIndex))
                        {
                            var streamExport = sourcePcc.GetUExport(streamUIndex);
                            if (streamExport.ClassName == "WwiseStream")
                            {
                                streams.Add(streamExport);
                            }
                        }
                    }
                }
            }

            var references = wwiseEventExport.GetProperty<ArrayProperty<StructProperty>>("References");
            if (references != null)
            {
                foreach (var reference in references)
                {
                    var relationships = reference.GetProp<StructProperty>("Relationships");
                    var referencedStreams = relationships?.GetProp<ArrayProperty<ObjectProperty>>("Streams");
                    if (referencedStreams == null)
                    {
                        continue;
                    }

                    foreach (var streamRef in referencedStreams)
                    {
                        if (sourcePcc.IsUExport(streamRef.Value) && seenStreams.Add(streamRef.Value))
                        {
                            var streamExport = sourcePcc.GetUExport(streamRef.Value);
                            if (streamExport.ClassName == "WwiseStream")
                            {
                                streams.Add(streamExport);
                            }
                        }
                    }
                }
            }

            return streams;
        }

        private void UpdateWwiseEventReferences(IMEPackage sourcePcc, ExportEntry eventExport, IReadOnlyDictionary<int, ExportEntry> clonedStreams, IEntry sourceRoot, IEntry targetRoot)
        {
            if (eventExport == null)
            {
                return;
            }

            var props = eventExport.GetProperties();
            var references = props.GetProp<ArrayProperty<StructProperty>>("References");
            if (references != null)
            {
                foreach (var reference in references)
                {
                    var relationships = reference.GetProp<StructProperty>("Relationships");
                    UpdateReferencedBank(sourcePcc, relationships, sourceRoot, targetRoot);
                    var referencedStreams = relationships?.GetProp<ArrayProperty<ObjectProperty>>("Streams");
                    if (referencedStreams == null)
                    {
                        continue;
                    }

                    for (int i = 0; i < referencedStreams.Count; i++)
                    {
                        int streamUIndex = referencedStreams[i].Value;
                        if (clonedStreams.TryGetValue(streamUIndex, out var clonedStream))
                        {
                            referencedStreams[i] = new ObjectProperty(clonedStream);
                        }
                    }
                }
            }

            UpdateReferencedBank(sourcePcc, props.GetProp<StructProperty>("Relationships"), sourceRoot, targetRoot);

            var wwiseEvent = ObjectBinary.From<WwiseEvent>(eventExport);
            if (wwiseEvent.Links != null)
            {
                foreach (var link in wwiseEvent.Links)
                {
                    for (int i = 0; i < link.WwiseStreams.Count; i++)
                    {
                        int streamUIndex = link.WwiseStreams[i];
                        if (clonedStreams.TryGetValue(streamUIndex, out var clonedStream))
                        {
                            link.WwiseStreams[i] = clonedStream.UIndex;
                        }
                    }
                }
            }

            eventExport.WritePropertiesAndBinary(props, wwiseEvent);
        }

        private void UpdateReferencedBank(IMEPackage sourcePcc, StructProperty relationships, IEntry sourceRoot, IEntry targetRoot)
        {
            var bankReference = relationships?.GetProp<ObjectProperty>("Bank");
            if (bankReference == null || bankReference.Value == 0)
            {
                return;
            }

            var sourceBankEntry = sourcePcc.GetEntry(bankReference.Value);
            if (sourceBankEntry is ExportEntry sourceBankExport)
            {
                var targetBankParent = CreateEquivalentPackagePath(sourceBankExport.Parent, sourceRoot, targetRoot);
                var clonedBank = EnsureClonedExport(sourcePcc, sourceBankExport, targetBankParent);
                bankReference.Value = clonedBank.UIndex;
            }
            else if (sourceBankEntry != null)
            {
                var existingBank = Pcc.FindEntry(sourceBankEntry.InstancedFullPath, sourceBankEntry.ClassName);
                bankReference.Value = existingBank?.UIndex ?? 0;
            }
        }

        private IEntry CreateEquivalentPackagePath(IEntry sourceParent, IEntry sourceRoot, IEntry targetRoot)
        {
            IEntry currentParent = targetRoot;
            foreach (var packageName in GetRelativePackagePath(sourceParent, sourceRoot))
            {
                currentParent = Pcc.CreatePackageExport(packageName, currentParent);
            }

            return currentParent;
        }

        private static IEnumerable<NameReference> GetRelativePackagePath(IEntry sourceParent, IEntry sourceRoot)
        {
            var packageNames = new Stack<NameReference>();
            for (var current = sourceParent; current != null && current != sourceRoot; current = current.Parent)
            {
                if (current is ExportEntry { ClassName: "Package" } packageExport)
                {
                    packageNames.Push(packageExport.ObjectName);
                }
                else
                {
                    break;
                }
            }

            return packageNames;
        }

        private ExportEntry EnsureClonedExport(IMEPackage sourcePcc, ExportEntry sourceExport, IEntry targetParent)
        {
            string targetPath = targetParent != null
                ? $"{targetParent.InstancedFullPath}.{sourceExport.ObjectName.Instanced}"
                : sourceExport.ObjectName.Instanced;

            var existingExport = Pcc.FindExport(targetPath, sourceExport.ClassName);
            if (existingExport != null)
            {
                return existingExport;
            }

            if (ReferenceEquals(sourcePcc, Pcc))
            {
                var samePackageClone = EntryCloner.CloneEntry(sourceExport, incrementIndex: false);
                samePackageClone.idxLink = targetParent?.UIndex ?? 0;
                return samePackageClone;
            }

            var targetExportClone = Pcc.CreateExport(sourceExport.ObjectName, sourceExport.ClassName, targetParent, indexed: false);
            targetExportClone.ObjectFlags = sourceExport.ObjectFlags;
            targetExportClone.ExportFlags = sourceExport.ExportFlags | (targetExportClone.ExportFlags & UnrealFlags.EExportFlags.ForcedExport);

            if (sourceExport.ClassName == "WwiseStream")
            {
                CloneWwiseStreamData(sourceExport, targetExportClone);
            }
            else if (sourceExport.ClassName == "WwiseEvent")
            {
                CloneWwiseEventData(sourceExport, targetExportClone);
            }
            else
            {
                targetExportClone.Data = sourceExport.Data;
            }

            return targetExportClone;
        }

        private void CloneWwiseStreamData(ExportEntry sourceStreamExport, ExportEntry targetStreamExport)
        {
            var props = sourceStreamExport.GetProperties();
            var sourceStream = sourceStreamExport.GetBinaryData<WwiseStream>();
            var targetStream = sourceStreamExport.GetBinaryData<WwiseStream>();

            if (sourceStream.IsPCCStored)
            {
                targetStream.EmbeddedData = sourceStream.EmbeddedData?.ToArray() ?? [];
                targetStream.DataSize = targetStream.EmbeddedData.Length;
                targetStream.DataOffset = 0;
            }
            else
            {
                string sourceAfcPath = sourceStream.GetPathToAFC();
                if (string.IsNullOrWhiteSpace(sourceAfcPath) || !File.Exists(sourceAfcPath))
                {
                    throw new FileNotFoundException($"Could not find source AFC for {sourceStreamExport.InstancedFullPath}.", sourceAfcPath);
                }

                string targetDirectory = Path.GetDirectoryName(Pcc.FilePath);
                string targetAfcPath = Path.Combine(targetDirectory, sourceStream.Filename + ".afc");
                Directory.CreateDirectory(targetDirectory);

                using var sourceFile = new FileStream(sourceAfcPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var targetFile = new FileStream(targetAfcPath, FileMode.Append, FileAccess.Write, FileShare.Read);

                sourceFile.Seek(sourceStream.DataOffset, SeekOrigin.Begin);
                targetStream.DataOffset = (int)targetFile.Length;
                targetStream.DataSize = 0;
                targetStream.EmbeddedData = null;

                var buffer = new byte[81920];
                int remaining = sourceStream.DataSize;
                while (remaining > 0)
                {
                    int read = sourceFile.Read(buffer, 0, Math.Min(buffer.Length, remaining));
                    if (read <= 0)
                    {
                        throw new EndOfStreamException($"Unexpected end of AFC data while copying {sourceStreamExport.InstancedFullPath}.");
                    }

                    targetFile.Write(buffer, 0, read);
                    targetStream.DataSize += read;
                    remaining -= read;
                }
            }

            targetStreamExport.WritePropertiesAndBinary(props, targetStream);
        }

        private void CloneWwiseEventData(ExportEntry sourceEventExport, ExportEntry targetEventExport)
        {
            var props = sourceEventExport.GetProperties();
            var sourceEvent = sourceEventExport.GetBinaryData<WwiseEvent>();

            targetEventExport.WritePropertiesAndBinary(props, sourceEvent);
        }

        private static string RebaseInstancedPath(string originalPath, string sourceRootPath, string targetRootPath)
        {
            if (string.IsNullOrWhiteSpace(originalPath) || string.IsNullOrWhiteSpace(sourceRootPath) || string.IsNullOrWhiteSpace(targetRootPath))
            {
                return originalPath;
            }

            string sourcePrefix = sourceRootPath + ".";
            if (!originalPath.StartsWith(sourcePrefix, StringComparison.OrdinalIgnoreCase))
            {
                return originalPath;
            }

            return targetRootPath + originalPath[sourceRootPath.Length..];
        }

        #endregion

        #region Anim dragging

        private struct FaceFXAnimDragDropObject
        {
            public List<Animation> anims;
            public string fromDlg;
            public string fromAnimset;
        }

        private Animation _pendingAnimationSelection;
        private bool _pendingAnimationToggle;
        private bool _animationDragStarted;

        private void animationListBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (ItemsControl.ContainerFromElement(animationListBox, e.OriginalSource as DependencyObject) is not ListBoxItem item
                || item.DataContext is not Animation animation)
            {
                ClearPendingAnimationSelection();
                dragStart = default;
                return;
            }

            dragStart = e.GetPosition(null);
            _animationDragStarted = false;

            bool ctrlPressed = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
            bool shiftPressed = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);

            if (item.IsSelected && ctrlPressed && !shiftPressed)
            {
                _pendingAnimationSelection = animation;
                _pendingAnimationToggle = true;
                e.Handled = true;
            }
            else if (item.IsSelected && !ctrlPressed && !shiftPressed && animationListBox.SelectedItems.Count > 1)
            {
                _pendingAnimationSelection = animation;
                _pendingAnimationToggle = false;
                e.Handled = true;
            }
            else
            {
                ClearPendingAnimationSelection();
            }
        }

        private void animationListBox_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_pendingAnimationSelection == null || _animationDragStarted)
            {
                ClearPendingAnimationSelection();
                return;
            }

            if (_pendingAnimationToggle)
            {
                animationListBox.SelectedItems.Remove(_pendingAnimationSelection);
                if (ReferenceEquals(SelectedAnimation, _pendingAnimationSelection))
                {
                    SelectedAnimation = animationListBox.SelectedItems.Cast<Animation>().LastOrDefault();
                }
            }
            else
            {
                animationListBox.SelectedItems.Clear();
                animationListBox.SelectedItem = _pendingAnimationSelection;
            }

            ClearPendingAnimationSelection();
        }

        private void animationListBox_MouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton == MouseButtonState.Pressed && !dragStart.Equals(default))
            {
                Vector diff = dragStart - e.GetPosition(null);
                if (Math.Abs(diff.X) > SystemParameters.MinimumHorizontalDragDistance || Math.Abs(diff.Y) > SystemParameters.MinimumVerticalDragDistance)
                {
                    try
                    {
                        dragStart = new Point(0, 0);
                        if (!(e.OriginalSource is ScrollViewer) && SelectedLine != null && CurrentLoadedExport != null)
                        {
                            var selectedAnimations = animationListBox.SelectedItems.Cast<Animation>().ToList();
                            if (selectedAnimations.Count == 0)
                            {
                                return;
                            }

                            _animationDragStarted = true;
                            var dragDropObject = new FaceFXAnimDragDropObject
                            {
                                anims = selectedAnimations.Select(CloneAnimation).ToList(),
                                fromDlg = SelectedLine.NameAsString,
                                fromAnimset = CurrentLoadedExport.InstancedFullPath
                            };
                            DragDrop.DoDragDrop(animationListBox, new DataObject("FaceFXAnim", dragDropObject), DragDropEffects.Copy);
                            ClearPendingAnimationSelection();
                        }
                    }
                    catch
                    {
                        return;
                    }
                }
            }
        }

        private void animationListBox_DragEnter(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent("FaceFXAnim"))
            {
                e.Effects = DragDropEffects.Copy;
            }
        }

        private void animationListBox_Drop(object sender, DragEventArgs e)
        {
            Window.GetWindow(this).RestoreAndBringToFront();
            if (e.Data.GetDataPresent("FaceFXAnim") && e.Data.GetData("FaceFXAnim") is FaceFXAnimDragDropObject d)
            {
                if (CurrentLoadedExport == null || SelectedLine == null
                    || (d.fromDlg == SelectedLine.NameAsString
                    && d.fromAnimset == CurrentLoadedExport.InstancedFullPath)) return;

                foreach (var anim in d.anims ?? [])
                {
                    var clonedAnim = CloneAnimation(anim);
                    Animations.Add(clonedAnim);
                    FaceFX.Names.FindOrAdd(clonedAnim.Name);
                }

                SaveChanges();
                UpdateAnimListBox();
            }
        }

        private static Animation CloneAnimation(Animation source)
        {
            return new Animation
            {
                Name = source.Name,
                Points = new LinkedList<CurvePoint>(source.Points.Select(p => new CurvePoint(p.InVal, p.OutVal, p.ArriveTangent, p.LeaveTangent, p.InterpMode))),
                IsReferenceAnim = false
            };
        }

        private void ClearPendingAnimationSelection()
        {
            _pendingAnimationSelection = null;
            _pendingAnimationToggle = false;
            _animationDragStarted = false;
        }
        #endregion

        private void DeleteAnim_Click(object sender, RoutedEventArgs e)
        {
            var selectedAnimations = animationListBox.SelectedItems.Cast<Animation>().ToList();
            if (SelectedLine == null || selectedAnimations.Count == 0)
            {
                return;
            }

            if (selectedAnimations.Contains(ReferenceAnimation))
            {
                ReferenceAnimation = null;
            }

            foreach (Animation animation in selectedAnimations)
            {
                Animations.Remove(animation);
            }

            SaveChanges();
            RefreshAnimationGraph();
            UpdateAnimationPreview();
        }

        private void DeleteAnimKeys_Click(object sender, RoutedEventArgs e)
        {
            var selectedAnimations = animationListBox.SelectedItems.Cast<Animation>().ToList();
            if (SelectedLine == null || selectedAnimations.Count == 0)
            {
                return;
            }

            foreach (Animation animation in selectedAnimations)
            {
                // Keep the graph and reference curve attached to the same point collection.
                animation.Points.Clear();
            }

            SaveChanges();
            RefreshAnimationGraph();
            UpdateAnimationPreview();
        }

        private void SelectForCompare_Click(object sender, RoutedEventArgs e)
        {
            ReferenceAnimation = SelectedAnimation;
        }

        private void AddAnimation_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedLine == null) { return; }

            string name = PromptDialog.Prompt(null, "New animation name");

            if (string.IsNullOrEmpty(name))
            {
                MessageBox.Show("Not a valid animation name", "Error", MessageBoxButton.OK);
                return;
            }

            Animation animation = new()
            {
                Name = name,
                Points = new()
            };

            Animations.Add(animation);
            SelectedLine.AnimationNames.Add(FaceFX.Names.FindOrAdd(animation.Name));

            // This writes the animations back to the export, which basically clones the data properly
            SaveChanges();
            UpdateAnimListBox();
        }

        private void CloneAnimation_Click(object sender, RoutedEventArgs e)
        {
            Animations.Add(SelectedAnimation);
            SelectedLine.AnimationNames.Add(FaceFX.Names.FindOrAdd(SelectedAnimation.Name));

            // This writes the animations back to the export, which basically clones the data properly
            SaveChanges();
            UpdateAnimListBox();
        }

        private void ClearLipSyncKeys_Click(object sender, RoutedEventArgs e)
        {
            foreach (var anim in Animations)
            {
                if (anim.Name.StartsWith("m_"))
                {
                    anim.Points = new LinkedList<CurvePoint>();
                }
            }
            SaveChanges();
        }

        private void ClearAnimations_Click(object sender, RoutedEventArgs e)
        {
            Animations.ClearEx();
            SaveChanges();
        }

        private void ReplaceAnimations_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedLine == null) { return; }

            string extID = PromptDialog.Prompt(null, "Line ID to copy the animations from:");

            FaceFXLineEntry extLineEntry = Lines.FirstOrDefault(l => l.Line.ID.CaseInsensitiveEquals(extID));
            if (string.IsNullOrEmpty(extID) || extLineEntry == null)
            {
                MessageBox.Show("The Line ID doesn't exist in the loaded FaceFX set", "Error", MessageBoxButton.OK);
                return;
            }

            string filter = ((MenuItem)sender).CommandParameter as string;

            // Save animations if required, otherwise make a new list
            List<Animation> animations = !string.IsNullOrEmpty(filter) ? Animations.Where(a => a.Name.StartsWith(filter)).ToList() : new();
            Animations.Clear();
            Animations.AddRange(animations); // Add back any saved animations

            // Add the external animations
            List<CurvePoint> extPoints = extLineEntry.Points.Select(p => new CurvePoint(p.time, p.weight, p.inTangent, p.leaveTangent)).ToList();
            for (int i = 0, pos = 0; i < extLineEntry.Line.AnimationNames.Count; i++)
            {
                int animLength = extLineEntry.Line.NumKeys[i];
                string animName = FaceFX.Names[extLineEntry.Line.AnimationNames[i]];

                // If a filter is passed, skip animations that contain the filter
                if (!string.IsNullOrEmpty(filter))
                {
                    if (animName.StartsWith(filter))
                    {
                        pos += animLength;
                        continue;
                    }
                }

                Animations.Add(new Animation
                {
                    Name = animName,
                    Points = new LinkedList<CurvePoint>(extPoints.Skip(pos).Take(animLength))
                }); ;

                SelectedLine.AnimationNames.Add(extLineEntry.Line.AnimationNames[i]);

                pos += animLength;
            }

            SaveChanges();
            UpdateAnimListBox();
        }

        private void DeleteLine_Click(object sender, RoutedEventArgs e)
        {
            FaceFX.Lines.Remove(SelectedLine);
            Lines.Remove(SelectedLineEntry);
            SaveChanges();
        }

        private void AddLine_Click(object sender, RoutedEventArgs e)
        {
            AddLine();
        }

        public void AddLine()
        {
            if (CurrentLoadedExport == null) return;

            bool isNonSpkr = CurrentLoadedExport.ObjectName.Name.Contains("NonSpkr");
            string id = "";
            IEntry audio = null;

            // Get the line name
            string name = PromptDialog.Prompt(null, "New line name");
            if (string.IsNullOrEmpty(name))
            {
                MessageBox.Show("Not a valid line name.", "Error", MessageBoxButton.OK);
                return;
            }

            // PREPARE THE REQUIRED ELEMENTS
            if (!isNonSpkr)
            {
                // Get the SoundCue or WwiseEvent export
                string prompt = PromptDialog.Prompt(null, $"Export number of the {(Pcc.Game.IsGame1() ? "SoundCue" : "WwiseEvent")} to reference:", "Audio reference");
                if (string.IsNullOrEmpty(prompt) || !int.TryParse(prompt, out int intPrompt) || intPrompt < 1 || !Pcc.TryGetEntry(intPrompt, out audio))
                {
                    MessageBox.Show("Invalid export number.", "Error", MessageBoxButton.OK);
                    return;
                }

                // Get the SoundNodeWave for ME1/LE1, as it uses a different convention for the line ID
                if (Pcc.Game.IsGame1())
                {
                    string nodeWavePrompt = PromptDialog.Prompt(null, $"Export number of the SoundNodeWave that references the SoundCue:", "SoundNodeWave reference");
                    if (string.IsNullOrEmpty(nodeWavePrompt) || !int.TryParse(nodeWavePrompt, out int expNum) || expNum < 1 || !Pcc.TryGetEntry(expNum, out IEntry soundNodeWave))
                    {
                        MessageBox.Show("Invalid export number.", "Error", MessageBoxButton.OK);
                        return;
                    }

                    id = soundNodeWave.ObjectName.Name;
                }
                else
                {
                    // Extract the StrRefID
                    id = name.Replace("FXA_", "", StringComparison.CurrentCultureIgnoreCase)
                        .Replace("_M", "", StringComparison.CurrentCultureIgnoreCase)
                        .Replace("_F", "", StringComparison.CurrentCultureIgnoreCase);
                }
            }

            int nameIdx = FaceFX.Names.FindIndex(l => string.Equals(l, name, StringComparison.CurrentCultureIgnoreCase));

            // CREATE THE LINE
            FaceFXLine line;
            if (!isNonSpkr)
            {
                line = new()
                {
                    NameIndex = nameIdx < 0 ? FaceFX.Names.Count : nameIdx,
                    NameAsString = name,
                    AnimationNames = new(),
                    Points = new(),
                    NumKeys = new(),
                    FadeInTime = 0.16F,
                    FadeOutTime = 0.22F,
                    Path = audio.InstancedFullPath,
                    ID = id,
                    Index = FaceFX.Lines.Count
                };
            }
            else
            {
                line = new()
                {
                    NameIndex = nameIdx < 0 ? FaceFX.Names.Count : nameIdx,
                    NameAsString = name,
                    AnimationNames = new(),
                    Points = new(),
                    NumKeys = new(),
                    FadeInTime = 0.16F,
                    FadeOutTime = 0.22F,
                    Path = "",
                    ID = "",
                    Index = -1
                };
            }
            FaceFXLineEntry entry = new(line);

            // CREATE ELEMENTS REQUIRING THE LINE
            if (!isNonSpkr)
            {
                ArrayProperty<ObjectProperty> referencedSoundCues = CurrentLoadedExport.GetProperty<ArrayProperty<ObjectProperty>>("ReferencedSoundCues")
                                                                    ?? new ArrayProperty<ObjectProperty>("ReferencedSoundCues");
                referencedSoundCues.Add(new ObjectProperty(audio.UIndex));
                CurrentLoadedExport.WriteProperty(referencedSoundCues);

                if (int.TryParse(entry.Line.ID, out int tlkID))
                {
                    entry.TLKString = TLKManagerWPF.GlobalFindStrRefbyID(tlkID, Pcc);
                }
            }

            if (nameIdx < 0) { FaceFX.Names.Add(line.NameAsString); }
            FaceFX.Lines.Add(line);
            Lines.Add(entry);
            SaveChanges();
        }

        private void CloneLine_Click(object sender, RoutedEventArgs e)
        {
            // HenBagle: We don't need to do anything with names here because we're cloning within the same file
            var newEntry = new FaceFXLineEntry(SelectedLine.Clone());
            newEntry.Line.Index = FaceFX.Lines.Count;
            FaceFX.Lines.Add(newEntry.Line);

            if (int.TryParse(newEntry.Line.ID, out int tlkID))
            {
                newEntry.TLKString = TLKManagerWPF.GlobalFindStrRefbyID(tlkID, Pcc);
            }

            Lines.Add(newEntry);
        }

        private void SortLines_Click(object sender, RoutedEventArgs e)
        {
            // Sort lines by TLKID (as per Bioware)
            Lines.Sort(l => l.TLKID);
            FaceFX.Lines.Sort((a, b) => int.Parse(a.ID).CompareTo(int.Parse(b.ID)));
            CurrentLoadedExport?.WriteBinary(FaceFX.Binary);
        }

        private void SetPaths_Click(object sender, RoutedEventArgs e)
        {
            // Set paths
            var eventRefs = CurrentLoadedExport.GetProperty<ArrayProperty<ObjectProperty>>("ReferencedSoundCues");
            if (eventRefs == null)
                return;
            foreach (var line in Lines)
            {
                var wwiseevent = Pcc.GetEntry(eventRefs[line.Line.Index].Value);
                if (wwiseevent != null)
                {
                    line.Line.Path = wwiseevent.InstancedFullPath;
                }
            }
            SaveChanges();
            UpdateTreeItems(FaceFX, SelectedLineEntry.Line);
        }
        private void SetEvent_Click(object sender, RoutedEventArgs e)
        {
            string soundName = $"VO_{SelectedLineEntry.TLKID}_{(SelectedLineEntry.IsMale ? "m" : "f")}";
            string eventName = WwiseEventNaming.GetPlayEventName(Pcc.Game, soundName);
            string fxaParent = CurrentLoadedExport.ParentInstancedFullPath;
            var wwEvent = Pcc.Exports.FirstOrDefault(e => e.ObjectNameString == eventName && e.ParentInstancedFullPath.Contains(fxaParent));
            if(wwEvent == null)
            {
                MessageBox.Show("No Event found in this dialogue.", "Error", MessageBoxButton.OK);
                return;
            }

            // Set EventRef
            var p = CurrentLoadedExport.GetProperties();
            var refs = p.GetProp<ArrayProperty<ObjectProperty>>("ReferencedSoundCues");
            if(refs.IsNull())
                refs = new ArrayProperty<ObjectProperty>("ReferencedSoundCues");
            if(refs.Count >= SelectedLine.Index)
            {
                for(int n = refs.Count; n <= SelectedLine.Index; n++)
                {
                    refs.Add(new ObjectProperty(0));
                }
            }
            refs[SelectedLine.Index] = new ObjectProperty(wwEvent);
            p.AddOrReplaceProp(refs);
            CurrentLoadedExport.WriteProperties(p);

            // Set path
            SelectedLine.Path = wwEvent.InstancedFullPath;
            SaveChanges();
            UpdateTreeItems(FaceFX, SelectedLineEntry.Line);
        }
        private void UpdateTreeItems(IFaceFXBinary animSet, FaceFXLine d)
        {
            TreeNodes.ClearEx();

            TreeNodes.Add(new FaceFXEditorTreeNode() { Header = $"Name : 0x{d.NameIndex:X8} \"{animSet.Names[d.NameIndex].Trim()}\"", DoubleClickAction = NameDoubleClick });
            TreeNodes.Add(new FaceFXEditorTreeNode() { Header = $"FadeInTime : {d.FadeInTime}", DoubleClickAction = FadeInDoubleClick });
            TreeNodes.Add(new FaceFXEditorTreeNode() { Header = $"FadeOutTime : {d.FadeOutTime}", DoubleClickAction = FadeOutDoubleClick });
            TreeNodes.Add(new FaceFXEditorTreeNode() { Header = $"Path : {d.Path}", DoubleClickAction = PathDoubleClick });
            TreeNodes.Add(new FaceFXEditorTreeNode() { Header = $"ID : {d.ID}", DoubleClickAction = IDDoubleClick });
            TreeNodes.Add(new FaceFXEditorTreeNode() { Header = $"Index : {d.Index} (0x{d.Index:X8})", DoubleClickAction = IndexDoubleClick });
            TreeNodes.Add(new FaceFXEditorTreeNode() { Header = $"Class : {(animSet.Binary is FaceFXAnimSet ? "FaceFXAnimSet" : "FaceFXAsset")}", DoubleClickAction = null });
        }

        private void IndexDoubleClick()
        {
            var result = PromptDialog.Prompt(this, "Please enter new value", "Legendary Explorer", SelectedLine.Index.ToString(), true);
            if (int.TryParse(result, out int i))
            {
                SelectedLine.Index = i;
            }
        }

        private void PathDoubleClick()
        {
            if (PromptDialog.Prompt(this, "Please enter new value", "Legendary Explorer", SelectedLine.Path, true) is string path)
            {
                SelectedLine.Path = path;
            }
        }

        private void IDDoubleClick()
        {
            if (PromptDialog.Prompt(this, "Please enter new value", "Legendary Explorer", SelectedLine.ID, true) is string id)
            {
                SelectedLine.ID = id;
                if (int.TryParse(id, out int tlkID))
                {
                    SelectedLineEntry.TLKString = TLKManagerWPF.GlobalFindStrRefbyID(tlkID, Pcc);
                }
            }
        }

        private void FadeOutDoubleClick()
        {
            var result = PromptDialog.Prompt(this, "Please enter new value", "Legendary Explorer", SelectedLine.FadeInTime.ToString(), true);
            if (float.TryParse(result, out var f))
            {
                SelectedLine.FadeOutTime = f;
            }
        }

        private void FadeInDoubleClick()
        {
            var result = PromptDialog.Prompt(this, "Please enter new value", "Legendary Explorer", SelectedLine.FadeInTime.ToString(), true);
            if (float.TryParse(result, out var f))
            {
                SelectedLine.FadeInTime = f;
            }
        }

        private void Graph_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key is Key.Delete or Key.Back)
            {
                graph.DeleteSelectedKey();
            }
        }

        (float start, float end, float span) GetTimeRange()
        {
            string startS = PromptDialog.Prompt(this, "Please enter start time:");
            string endS = PromptDialog.Prompt(this, "Please enter end time:");
            if (!(float.TryParse(startS, out float start) && float.TryParse(endS, out float end)))
            {
                MessageBox.Show("You must enter two valid time values. For example, 3 and a half seconds would be entered as: 3.5");
                return (0, 0, -1);
            }
            float span = end - start;
            if (span <= 0)
            {
                MessageBox.Show("The end time must be after the start time!");
                return (0, 0, -1);
            }
            return (start, end, span);
        }

        private void DelLineSec_Click(object sender, RoutedEventArgs e)
        {
            var (start, end, span) = GetTimeRange();
            if (span < 0)
            {
                return;
            }
            var newPoints = new List<FaceFXControlPoint>();
            for (int i = 0, j = 0; i < SelectedLine.NumKeys.Count; i++)
            {
                int keptPoints = 0;
                for (int k = 0; k < SelectedLine.NumKeys[i]; k++)
                {
                    FaceFXControlPoint tmp = SelectedLine.Points[j + k];
                    if (tmp.time < start)
                    {
                        newPoints.Add(tmp);
                        keptPoints++;
                    }
                    else if (tmp.time > end)
                    {
                        tmp.time -= span;
                        newPoints.Add(tmp);
                        keptPoints++;
                    }
                }
                j += SelectedLine.NumKeys[i];
                SelectedLine.NumKeys[i] = keptPoints;
            }
            SelectedLineEntry.Points = newPoints;
            CurrentLoadedExport?.WriteBinary(FaceFX.Binary);
            UpdateAnimListBox();
        }

        public struct LineSection
        {
            //don't alter capitalization of these fields, since that will break deserialization.
            public float span;
            public Dictionary<string, List<FaceFXControlPoint>> animSecs;
        }

        private void ImpLineSec_Click(object sender, RoutedEventArgs e)
        {
            string startS = PromptDialog.Prompt(this, "Please enter the time to insert at");
            if (!float.TryParse(startS, out float start))
            {
                MessageBox.Show("You must enter two valid time values. For example, 3 and a half seconds would be entered as: 3.5");
                return;
            }
            var ofd = new OpenFileDialog
            {
                Filter = "*.json|*.json",
                CheckFileExists = true,
                CustomPlaces = AppDirectories.GameCustomPlaces
            };
            if (DirectoryMemory.ShowDialog(ofd) == true)
            {
                var lineSec = JsonConvert.DeserializeObject<LineSection>(File.ReadAllText(ofd.FileName));
                var newPoints = new List<FaceFXControlPoint>();
                for (int i = 0, j = 0; i < SelectedLine.AnimationNames.Count; i++)
                {
                    int k = 0;
                    int newNumPoints = 0;
                    FaceFXControlPoint tmp;
                    for (; k < SelectedLine.NumKeys[i]; k++)
                    {
                        tmp = SelectedLine.Points[j + k];
                        if (tmp.time >= start)
                        {
                            break;
                        }
                        newPoints.Add(tmp);
                        newNumPoints++;
                    }
                    string animName = FaceFX.Names[SelectedLine.AnimationNames[i]];
                    if (lineSec.animSecs.TryGetValue(animName, out List<FaceFXControlPoint> points))
                    {
                        newPoints.AddRange(points.Select(p => { p.time += start; return p; }));
                        newNumPoints += points.Count;
                        lineSec.animSecs.Remove(animName);
                    }
                    for (; k < SelectedLine.NumKeys[i]; k++)
                    {
                        tmp = SelectedLine.Points[j + k];
                        tmp.time += lineSec.span;
                        newPoints.Add(tmp);
                        newNumPoints++;
                    }
                    j += SelectedLine.NumKeys[i];
                    SelectedLine.NumKeys[i] = newNumPoints;
                }
                //if the line we are importing from had more animations than this one, we need to add some animations
                if (lineSec.animSecs.Count > 0)
                {
                    foreach ((string name, List<FaceFXControlPoint> points) in lineSec.animSecs)
                    {
                        SelectedLine.AnimationNames.Add(FaceFX.Names.FindOrAdd(name));
                        SelectedLine.NumKeys.Add(points.Count);
                        newPoints.AddRange(points.Select(p => { p.time += start; return p; }));
                    }
                }
                SelectedLineEntry.Points = newPoints;
                CurrentLoadedExport?.WriteBinary(FaceFX.Binary);
                UpdateAnimListBox();
            }
        }

        private void ExpLineSec_Click(object sender, RoutedEventArgs e)
        {
            var (start, end, span) = GetTimeRange();
            if (span < 0)
            {
                return;
            }
            var animSecs = new Dictionary<string, List<FaceFXControlPoint>>();
            for (int i = 0, j = 0; i < SelectedLine.AnimationNames.Count; i++)
            {
                var points = new List<FaceFXControlPoint>();
                for (int k = 0; k < SelectedLine.NumKeys[i]; k++)
                {
                    FaceFXControlPoint tmp = SelectedLine.Points[j + k];
                    if (tmp.time >= start && tmp.time <= end)
                    {
                        tmp.time -= start;
                        points.Add(tmp);
                    }
                }
                j += SelectedLine.NumKeys[i];
                animSecs.Add(FaceFX.Names[SelectedLine.AnimationNames[i]], points);
            }
            string output = JsonConvert.SerializeObject(new LineSection { span = span + 0.01f, animSecs = animSecs });
            var sfd = new SaveFileDialog
            {
                Filter = "*.json|*.json",
                AddExtension = true
            };
            if (DirectoryMemory.ShowDialog(sfd) == true)
            {
                File.WriteAllText(sfd.FileName, output);
            }
        }

        private void ExportLineToXML_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedLineEntry == null)
            {
                MessageBox.Show(Window.GetWindow(this), "Select a line to export first.", "No line selected", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            SaveChanges();
            string lineName = SelectedLineEntry.Line.NameAsString;
            var sfd = new SaveFileDialog
            {
                Filter = "*.xml|*.xml",
                AddExtension = true,
                FileName = $"{SanitizeXmlFileName(lineName)}.xml",
                CustomPlaces = AppDirectories.GameCustomPlaces
            };
            if (DirectoryMemory.ShowDialog(sfd) == true)
            {
                SaveFaceFXLinesToXml(sfd.FileName, [SelectedLineEntry.Line]);
            }
        }

        private void ExportAllLinesToXML_Click(object sender, RoutedEventArgs e)
        {
            if (Lines.Count == 0)
            {
                MessageBox.Show(Window.GetWindow(this), "There are no lines to export.", "No lines", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            SaveChanges();
            string exportName = CurrentLoadedExport?.ObjectNameString ?? "FaceFXLines";
            var sfd = new SaveFileDialog
            {
                Filter = "*.xml|*.xml",
                AddExtension = true,
                FileName = $"{SanitizeXmlFileName(exportName)}_Lines.xml",
                CustomPlaces = AppDirectories.GameCustomPlaces
            };
            if (DirectoryMemory.ShowDialog(sfd) == true)
            {
                SaveFaceFXLinesToXml(sfd.FileName, Lines.Select(entry => entry.Line));
            }
        }

        private void CopyAllLineTlkTextToClipboard_Click(object sender, RoutedEventArgs e)
        {
            if (Lines.Count == 0)
            {
                MessageBox.Show(Window.GetWindow(this), "There are no lines to copy.", "No lines", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            Clipboard.SetText(string.Join(Environment.NewLine, Lines.Select(entry => (entry.TLKString ?? string.Empty).Trim('"', '“', '”'))));
        }

        private void SaveFaceFXLinesToXml(string fileName, IEnumerable<FaceFXLine> lines)
        {
            var doc = new XDocument(
                new XDeclaration("1.0", "UTF-8", null),
                new XElement("actor",
                    new XAttribute("name", CurrentLoadedExport?.ObjectNameString ?? "FaceFX"),
                    new XAttribute("version", "1740"),
                    new XAttribute("path", ""),
                    new XElement("animation_groups",
                        new XElement("animation_group",
                            new XAttribute("name", CurrentLoadedExport?.ObjectNameString ?? "FaceFX"),
                            lines.Select(CreateFaceFXLineXml)))));

            doc.Save(fileName);
        }

        private XElement CreateFaceFXLineXml(FaceFXLine line)
        {
            return new XElement("animation",
                new XAttribute("name", line.NameAsString),
                new XAttribute("id", line.ID ?? ""),
                new XAttribute("path", line.Path ?? ""),
                new XAttribute("index", line.Index),
                new XElement("curves", GetLineCurveElements(line)));
        }

        private IEnumerable<XElement> GetLineCurveElements(FaceFXLine line)
        {
            for (int i = 0, pointIndex = 0; i < line.AnimationNames.Count; i++)
            {
                string curveName = FaceFX.Names[line.AnimationNames[i]];
                int pointCount = line.NumKeys[i];
                yield return new XElement("curve",
                    new XAttribute("name", curveName),
                    string.Join(" ", line.Points.Skip(pointIndex).Take(pointCount).SelectMany(point => new[]
                    {
                        point.time.ToString("F6", CultureInfo.InvariantCulture),
                        point.weight.ToString("F6", CultureInfo.InvariantCulture),
                        point.inTangent.ToString("F6", CultureInfo.InvariantCulture),
                        point.leaveTangent.ToString("F6", CultureInfo.InvariantCulture)
                    })));
                pointIndex += pointCount;
            }
        }

        private static string SanitizeXmlFileName(string fileName)
        {
            string sanitized = string.Join("_", fileName.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries));
            return string.IsNullOrWhiteSpace(sanitized) ? "FaceFXLine" : sanitized;
        }

        private void OffsetKeysAfterTime_Click(object sender, RoutedEventArgs e)
        {
            string startS = PromptDialog.Prompt(this, "Please enter the start time (keys at or after this time will be offset):");
            string offsetS = PromptDialog.Prompt(this, "Please enter offset amount:");
            if (!(float.TryParse(startS, out float start) && float.TryParse(offsetS, out float offset)))
            {
                MessageBox.Show("You must enter two valid time values. For example, 3 and a half seconds would be entered as: 3.5");
                return;
            }
            for (int i = 0, j = 0; i < SelectedLine.NumKeys.Count; i++)
            {
                for (int k = 0; k < SelectedLine.NumKeys[i]; k++)
                {
                    if (k > 0 && (SelectedLine.Points[j + k].time + offset <= SelectedLine.Points[j + k - 1].time))
                    {
                        MessageBox.Show($"Offsetting every key after {start} by {offset} would lead to reordering in at least one animation",
                                        "Cannot Reorder keys", MessageBoxButton.OK, MessageBoxImage.Error);
                        return;
                    }
                }

                j += SelectedLine.NumKeys[i];
            }
            for (int i = 0; i < SelectedLine.Points.Count; i++)
            {
                if (SelectedLine.Points[i].time >= start)
                {
                    var tmp = SelectedLine.Points[i];
                    tmp.time += offset;
                    SelectedLine.Points[i] = tmp;
                }
            }
            CurrentLoadedExport?.WriteBinary(FaceFX.Binary);
            UpdateAnimListBox();
        }

        private void ExportToExcel_Click(object sender, RoutedEventArgs e)
        {
            var curve = graph.SelectedCurve;
            var workbook = new XLWorkbook();
            var worksheet = workbook.Worksheets.Add("Curve");
            //Setup XL
            worksheet.Cell(1, 1).Value = "Time";
            worksheet.Cell(1, 2).Value = curve.Name;
            int xlrow = 1;
            //write data to list
            foreach (var point in curve.CurvePoints)
            {
                xlrow++;
                float time = point.InVal;
                float value = point.OutVal;
                worksheet.Cell(xlrow, 1).Value = point.InVal;
                worksheet.Cell(xlrow, 2).Value = point.OutVal;
            }

            CommonSaveFileDialog m = new CommonSaveFileDialog
            {
                Title = "Select excel output",
                DefaultFileName = $"{SelectedLine.NameAsString}_{curve.Name}.xlsx",
                DefaultExtension = "xlsx",
            };
            m.Filters.Add(new CommonFileDialogFilter("Excel Files", "*.xlsx"));
            var owner = Window.GetWindow(this);
            if (DirectoryMemory.ShowDialog(m, owner) == CommonFileDialogResult.Ok)
            {
                owner.RestoreAndBringToFront();
                try
                {
                    workbook.SaveAs(m.FileName);
                    MessageBox.Show($"Curve exported to {System.IO.Path.GetFileName(m.FileName)}.");
                }
                catch
                {
                    MessageBox.Show($"Save to {System.IO.Path.GetFileName(m.FileName)} failed.\nCheck the excel file is not open.");
                }
            }
        }

        private void ImportFromExcel_Click(object sender, RoutedEventArgs e)
        {
            var wdlg = MessageBox.Show("Do you want to import a new curve from Excel and overwrite the existing curve values?\n \nThe sheet must be in the correct format:\n- Headers must match the overwritten curve\n- All cells must contain a value\n- Time values must be ordered.\n- Values only, no links or formulas", "Import Curves", MessageBoxButton.OKCancel);
            if (wdlg == MessageBoxResult.Cancel)
                return;

            var curve = graph.SelectedCurve;
            var oDlg = new OpenFileDialog //Load Excel
            {
                Filter = "Excel Files (*.xlsx)|*.xlsx",
                Title = "Import Excel table",
                CustomPlaces = AppDirectories.GameCustomPlaces
            };

            if (DirectoryMemory.ShowDialog(oDlg) != true)
                return;

            var Workbook = new XLWorkbook(oDlg.FileName);
            IXLWorksheet iWorksheet;
            if (Workbook.Worksheets.Count() > 1)
            {
                try
                {
                    iWorksheet = Workbook.Worksheet(1);
                }
                catch
                {
                    MessageBox.Show("Curve Sheet not found");
                    return;
                }
            }
            else
            {
                iWorksheet = Workbook.Worksheet(1);
            }

            try
            {
                var xlrowCount = iWorksheet.RowsUsed().Count();
                //Check headers
                var returned = (string)iWorksheet.Cell(1, 2).Value; //2 as XL starts at 1, and skip time column
                if (SelectedAnimation.Name != returned)
                {
                    var chkbx = MessageBox.Show("The imported column header does not match current selection.\n", "Import Curves", MessageBoxButton.OK);
                    return;
                }

                //Check time is in order
                float previoustime = -9999;
                for (int row = 2; row <= xlrowCount; row++)
                {
                    var t = iWorksheet.Cell(row, 1).Value.ToString();
                    if (!float.TryParse(t, out float time) || time < previoustime)
                    {
                        MessageBox.Show("The imported timings are not in order.\nPlease check import sheet.  Aborting.", "Import Curves", MessageBoxButton.OK);
                        return;
                    }
                    previoustime = time;
                }
                //CHECK Every cell has a numeric value
                foreach (var cell in iWorksheet.RangeUsed().Cells())
                {
                    if (cell.IsNull() || cell.IsEmpty())
                    {
                        MessageBox.Show("The sheet contains empty cells.\nPlease check import sheet.  Aborting.", "Import Curves", MessageBoxButton.OK);
                        return;
                    }
                    if (cell.Address.RowNumber > 1 && !float.TryParse(cell.Value.ToString(), out float f))
                    {
                        MessageBox.Show("The values contain text.\nPlease check import sheet.  Aborting.", "Import Curves", MessageBoxButton.OK);
                        return;
                    }
                }

                //Import data to curve
                var newCurvePoints = new LinkedList<CurvePoint>();
                for (int xlrow = 2; xlrow <= xlrowCount; xlrow++) //Get Excel points start at 2 because top contains headers
                {
                    var time = iWorksheet.Cell(xlrow, 1).Value.ToString();
                    var outval = iWorksheet.Cell(xlrow, 2).Value.ToString();
                    if (outval != null && float.TryParse(time, out float t) && float.TryParse(outval, out float v))
                    {
                        var point = new CurvePoint(t, v, 0, 0, EInterpCurveMode.CIM_CurveUser);
                        newCurvePoints.AddLast(point);
                    }
                    else
                    {
                        MessageBox.Show("Data error. Aborted");
                        return;
                    }
                }
                SelectedAnimation.Points.Clear();
                foreach (CurvePoint point in newCurvePoints)
                {
                    SelectedAnimation.Points.AddLast(point);
                }

                graph.SelectedCurve = SelectedAnimation.ToCurve(SaveChanges);
                graph.Paint(true);
                SaveChanges();
            }
#if DEBUG
            catch (Exception exp)
#else
            catch (Exception)
#endif
            {
                MessageBox.Show("Import failed. Check Import data.\n", "Error");
#if DEBUG
                MessageBox.Show($"{exp.FlattenException()}", "Error");
#endif
            }
        }

        public interface IFaceFXBinary
        {
            List<string> Names { get; }
            List<FaceFXLine> Lines { get; }
            ObjectBinary Binary { get; }
        }

        internal class FaceFXAssetHandler : IFaceFXBinary
        {
            private FaceFXAsset Asset;
            public ObjectBinary Binary => Asset;
            public List<string> Names => Asset.Names;
            public List<FaceFXLine> Lines => Asset.Lines;

            public FaceFXAssetHandler(ExportEntry export)
            {
                Asset = export.GetBinaryData<FaceFXAsset>();
            }
        }

        internal class FaceFXAnimSetHandler : IFaceFXBinary
        {
            private FaceFXAnimSet AnimSet;
            public ObjectBinary Binary => AnimSet;
            public List<string> Names => AnimSet.Names;
            public List<FaceFXLine> Lines => AnimSet.Lines;

            public FaceFXAnimSetHandler(ExportEntry export)
            {
                AnimSet = export.GetBinaryData<FaceFXAnimSet>();
            }
        }

        private void FaceFXAnimSetEditorControl_OnUnloaded(object sender, RoutedEventArgs e)
        {
            // Called when the control is no longer visible.
            graph?.ExtraXLines.Remove(PlayheadPositionLine);
            PlayheadPositionLine.existingLine = null;
            PlayheadPositionLine.existingLabel = null;
            if (audioPlayer != null)
            {
                audioPlayer.SeekbarPositionChanged -= AudioPositionChanged;
                audioPlayer.PlaybackStateChanged -= AudioPlaybackStateChanged;
            }
            audioPlayer?.StopPlaying();
            if (animPreview != null)
            {
                animPreview.AnimTimeChanged -= OnAnimPreviewTimeChanged;
                animPreview.IsPlayingChanged -= OnAnimPreviewIsPlayingChanged;
            }
        }

        private void FaceFXAnimSetEditorControl_OnLoaded(object sender, RoutedEventArgs e)
        {
            if (graph != null && !graph.ExtraXLines.Contains(PlayheadPositionLine))
            {
                graph.ExtraXLines.Add(PlayheadPositionLine);
            }

            if (audioPlayer != null)
            {
                audioPlayer.SeekbarPositionChanged += AudioPositionChanged;
                audioPlayer.PlaybackStateChanged += AudioPlaybackStateChanged;
            }

            if (animPreview != null)
            {
                animPreview.AnimTimeChanged += OnAnimPreviewTimeChanged;
                animPreview.IsPlayingChanged += OnAnimPreviewIsPlayingChanged;
            }
        }

        private void AudioPositionChanged(object sender, AudioPlayheadEventArgs e)
        {
            UpdatePlayheadLine(e.PlayheadTime);
        }

        private void OnAnimPreviewTimeChanged(float time)
        {
            UpdatePlayheadLine(time);
            if (audioPlayer.IsPaused && time >= 0 && time < audioPlayer.CurrentTrackLength)
            {
                audioPlayer.StartOrPausePlaying(time);
            }
        }

        private void OnAnimPreviewIsPlayingChanged(bool isPlaying)
        {
            if (isPlaying)
            {
                if (!audioPlayer.IsPlaying && audioPlayer.CanStartPlayback())
                {
                    audioPlayer.InitAudio();
                }
            }
            else
            {
                audioPlayer.StopPlaying();
            }
        }

        private void UpdateAnimationPreview()
        {
            if (animPreview == null || SelectedLineEntry == null || _fxActorForPreview == null)
            {
                animPreview?.ClearAnimation();
                return;
            }

            animPreview.LoadFaceFxAnimation(_fxActorForPreview, FaceFX.Binary as FaceFXAnimSet, SelectedLineEntry.Line);
        }

        private void UpdatePlayheadLine(double position)
        {
            PlayheadPositionLine.Position = position;
            if (PlayheadPositionLine.existingLabel is not null && PlayheadPositionLine.existingLine is not null)
            {
                Canvas.SetLeft(PlayheadPositionLine.existingLine, graph.toLocalX(PlayheadPositionLine.Position));
                Canvas.SetLeft(PlayheadPositionLine.existingLabel, graph.toLocalX(PlayheadPositionLine.Position));
                PlayheadPositionLine.existingLabel.Content = PlayheadPositionLine.Position.ToString("0.00");
            }
            else
            {
                graph.Paint();
            }
        }

        private void AudioPlaybackStateChanged(object sender, bool isPlaying)
        {
        }

        private void NameDoubleClick()
        {
            var result = PromptDialog.Prompt(this, "Please enter new value", "Legendary Explorer", FaceFX.Names.ElementAtOrDefault(SelectedLine.NameIndex), true);
            if (result is "" or null)
            {
                return;
            }
            if (FaceFX.Names.Contains(result))
            {
                SelectedLine.NameIndex = FaceFX.Names.IndexOf(result);
                SelectedLine.NameAsString = result;
            }
            else
            {
                FaceFX.Names.Add(result);
                SelectedLine.NameIndex = FaceFX.Names.Count - 1;
                SelectedLine.NameAsString = result;
            }
        }

        private void OnTreeItemMouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (treeView.SelectedItem is FaceFXEditorTreeNode ffetvn)
            {
                ffetvn.DoubleClickAction?.Invoke();
            }

            UpdateTreeItems(FaceFX, SelectedLine);
            linesListBox.Focus();
            SaveChanges();
            /*
            var t = treeView.Sele;
            if (t == null)
                return;
            string result;
            float f;
            int subidx = t.Index;
            switch (subidx)
            {
                
                case 3://Path
                    if (PromptDialog.Prompt(this, "Please enter new value", "Legendary Explorer", SelectedLine.Path, true) is string path)
                    {
                        SelectedLine.Path = path;
                        break;
                    }
                    return;
                case 4://ID
                    if (PromptDialog.Prompt(this, "Please enter new value", "Legendary Explorer", SelectedLine.ID, true) is string id)
                    {
                        SelectedLine.ID = id;
                        if (int.TryParse(id, out int tlkID))
                        {
                            SelectedLineEntry.TLKString = TLKManagerWPF.GlobalFindStrRefbyID(tlkID, Pcc);
                        }
                        break;
                    }
                    return;
                case 5://index
                    result = PromptDialog.Prompt(this, "Please enter new value", "Legendary Explorer", SelectedLine.Index.ToString(), true);
                    if (int.TryParse(result, out int i))
                    {
                        SelectedLine.Index = i;
                        break;
                    }
                    return;
                default:
                    return;
            }*/

        }

        private void ChangeAnimName_Click(object sender, RoutedEventArgs e)
        {
            if (PromptDialog.Prompt(this, "Enter new name", "Animation Name Change", SelectedAnimation.Name, true) is string newName && newName != "")
            {
                SelectedAnimation.Name = newName;
                SaveChanges();
            }
        }

        private void ImportTracksFromXML_Click(object sender, RoutedEventArgs e)
        {
            var ofd = new OpenFileDialog
            {
                Filter = "*.xml|*.xml",
                CheckFileExists = true,
                CustomPlaces = AppDirectories.GameCustomPlaces
            };
            if (DirectoryMemory.ShowDialog(ofd) == true)
            {
                #region xml import

                var xmlDoc = XElement.Load(ofd.FileName);
                var animations = xmlDoc.Descendants("animation_groups").Descendants("animation_group").Descendants("animation").ToList();
                XElement animationElement;
                if (animations.Count is 0)
                {
                    MessageBox.Show(Window.GetWindow(this), "No animations found in this xml file!");
                    return;
                }
                if (animations.Count > 1)
                {
                    var animNames = animations.Select((x, i) => x.Attribute("name")?.Value ?? i.ToString()).ToList();
                    var chosenName = InputComboBoxDialog.GetValue(this, "Choose which to animation to import.", "Choose Animation", animNames, animNames[0]);
                    if (chosenName is null)
                    {
                        return;
                    }
                    animationElement = animations.Find(x => x.Attribute("name")?.Value == chosenName);
                }
                else
                {
                    animationElement = animations[0];
                }
                LineSection lineSec = ReadXMLAnimation(animationElement);

                #endregion

                var newPoints = new List<FaceFXControlPoint>();
                for (int i = 0, j = 0; i < SelectedLine.AnimationNames.Count; i++)
                {
                    int newNumPoints = 0;
                    string animName = FaceFX.Names[SelectedLine.AnimationNames[i]];
                    if (lineSec.animSecs.TryGetValue(animName, out List<FaceFXControlPoint> points))
                    {
                        newPoints.AddRange(points);
                        newNumPoints += points.Count;
                        lineSec.animSecs.Remove(animName);
                    }
                    else
                    {
                        for (int k = 0; k < SelectedLine.NumKeys[i]; k++)
                        {
                            newPoints.Add(SelectedLine.Points[j + k]);
                            newNumPoints++;
                        }
                    }
                    j += SelectedLine.NumKeys[i];
                    SelectedLine.NumKeys[i] = newNumPoints;
                }
                //add new animations
                if (lineSec.animSecs.Count > 0)
                {
                    foreach ((string name, List<FaceFXControlPoint> points) in lineSec.animSecs)
                    {
                        SelectedLine.AnimationNames.Add(FaceFX.Names.FindOrAdd(name));
                        SelectedLine.NumKeys.Add(points.Count);
                        newPoints.AddRange(points);
                    }
                }
                SelectedLineEntry.Points = newPoints;
                CurrentLoadedExport?.WriteBinary(FaceFX.Binary);
                UpdateAnimListBox();
            }
        }

        private static LineSection ReadXMLAnimation(XElement animationElement)
        {
            var curveNodes = animationElement.Descendants("curves").Descendants();
            var lineSec = new LineSection { animSecs = [] };
            float firstTime = float.MaxValue;
            float lastTime = float.MinValue;
            foreach (XElement curveNode in curveNodes)
            {
                string curveName = curveNode.Attribute("name")?.Value;
                if (curveName is null)
                {
                    continue;
                }
                if (curveNode.Value is string value)
                {
                    var keys = value.Trim().Split(' ').Select(s =>
                    {
                        if (float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float result))
                        {
                            return result;
                        }
                        return 0f;
                    }).ToArray();
                    var points = new List<FaceFXControlPoint>();
                    for (int i = 0; i + 3 < keys.Length; i += 4)
                    {
                        firstTime = MathF.Min(firstTime, keys[i]);
                        lastTime = MathF.Max(firstTime, keys[i]);
                        points.Add(new FaceFXControlPoint
                        {
                            time = keys[i],
                            weight = keys[i + 1],
                            inTangent = keys[i + 2],
                            leaveTangent = keys[i + 3]
                        });
                    }
                    lineSec.animSecs.Add(curveName, points);
                }
            }
            lineSec.span = MathF.Max(0, lastTime - firstTime);
            return lineSec;
        }

        public void AutoIndexLines()
        {
            if (Lines?.Count is not > 0) return;

            for (int i = 0; i < Lines.Count; i++)
            {
                Lines[i].Line.Index = i;
            }
            SaveChanges();
            if (SelectedLineEntry != null)
            {
                UpdateTreeItems(FaceFX, SelectedLineEntry.Line);
            }
        }

        public void ReAssignLineIds()
        {
            if (Lines?.Count is not > 0) return;


            if (PromptDialog.Prompt(this, "Please enter start of ID range", "Legendary Explorer", "", true, tlkPackage: Pcc) is string idString)
            {
                if (!int.TryParse(idString, out int tlkID) || tlkID < 0)
                {
                    MessageBox.Show(Window.GetWindow(this), $"'{idString}' is not a positive integer");
                    return;
                }
                foreach (FaceFXLineEntry lineEntry in Lines)
                {
                    lineEntry.TLKID = tlkID;
                    lineEntry.TLKString = TLKManagerWPF.GlobalFindStrRefbyID(tlkID, Pcc);
                    lineEntry.Line.ID = idString;

                    string oldName = lineEntry.Line.NameAsString;
                    Match match = Regex.Match(oldName, @"\d+", RegexOptions.RightToLeft);
                    string newName = lineEntry.Line.NameAsString = $"{oldName[..match.Index]}{idString}{oldName[(match.Index + match.Length)..]}";
                    if (FaceFX.Names.Contains(newName))
                    {
                        lineEntry.Line.NameIndex = FaceFX.Names.IndexOf(newName);
                    }
                    else
                    {
                        FaceFX.Names.Add(newName);
                        lineEntry.Line.NameIndex = FaceFX.Names.Count - 1;
                    }
                    lineEntry.OnPropertyChanged(nameof(lineEntry.Name));

                    string oldPath = lineEntry.Line.Path;
                    match = Regex.Match(oldPath, @"\d+", RegexOptions.RightToLeft);
                    lineEntry.Line.Path = $"{oldPath[..match.Index]}{idString}{oldPath[(match.Index + match.Length)..]}";

                    tlkID++;
                    idString = tlkID.ToString();
                }
                SaveChanges();
            }
        }

        private void AddLinesFromXML()
        {
            if (CurrentLoadedExport == null) return;

            bool isNonSpkr = CurrentLoadedExport.ObjectName.Name.Contains("NonSpkr");
            bool isF = CurrentLoadedExport.ObjectName.Name.EndsWith("_F");

            var ofd = new OpenFileDialog
            {
                Filter = "*.xml|*.xml",
                CheckFileExists = true,
                CustomPlaces = AppDirectories.GameCustomPlaces
            };
            if (DirectoryMemory.ShowDialog(ofd) != true)
            {
                return;
            }
            var xmlDoc = XElement.Load(ofd.FileName);
            var animations = xmlDoc.Descendants("animation_groups").Descendants("animation_group").Descendants("animation").ToList();
            int animCount = animations.Count;
            if (animCount is 0)
            {
                MessageBox.Show(Window.GetWindow(this), "No animations found in this xml file!");
                return;
            }
            int tlkID = (Lines?.LastOrDefault()?.TLKID ?? -1) + 1;
            string tlkIDString = "";
            string audioPackage = null;
            if (!isNonSpkr)
            {
                tlkIDString = PromptDialog.Prompt(this, "Please enter an initial TLK ID", defaultValue: tlkID.ToString(), selectText: true,
                validator: response =>
                {
                    if (int.TryParse(response, out int id))
                    {
                        return (true, $"Lines will use TLK IDs {id} to {id + animCount}");
                    }
                    return (false, $"'{response}' is an invalid TLK ID");
                });
                if (tlkIDString is null) return;
                tlkID = int.Parse(tlkIDString);
                var pckExp = EntrySelector.GetEntry<ExportEntry>(Window.GetWindow(this), Pcc, "Select Package audio exports are (or will be) in.", exp => exp.ClassName is "Package");
                if (pckExp is null) return;
                audioPackage = pckExp.InstancedFullPath;
            }

            ArrayProperty<ObjectProperty> referencedSoundCues = null;
            if (!isNonSpkr)
            {
                referencedSoundCues = CurrentLoadedExport.GetProperty<ArrayProperty<ObjectProperty>>("ReferencedSoundCues")
                                                                    ?? new ArrayProperty<ObjectProperty>("ReferencedSoundCues");
            }

            var lineSections = animations.Select(ReadXMLAnimation);

            var lines = new List<FaceFXLine>();
            var lineEntries = new List<FaceFXLineEntry>();
            int numSoundCuesAdded = 0;
            int lineIdx = FaceFX.Lines.Count;
            foreach (var lineSec in lineSections)
            {
                FaceFXLine line = new()
                {
                    AnimationNames = [],
                    Points = [],
                    NumKeys = [],
                    FadeInTime = 0.16F,
                    FadeOutTime = 0.22F,
                    Path = "",
                    ID = "",
                    Index = -1
                };
                if (!isNonSpkr)
                {
                    if (Pcc.Game.IsGame1())
                    {
                        line.NameAsString = $"FXA_{tlkID}{(isF ? "" : "_M")}";
                        line.Path = $"{audioPackage}.VO_{tlkID}{(isF ? "" : "_m")}_Play";
                        line.ID = $"{audioPackage.Replace("_N", "")}:VO_{tlkID}{(isF ? "" : "_m")}_Play";
                    }
                    else
                    {
                        line.NameAsString = $"FXA_{tlkID}_{(isF ? 'F' : 'M')}";
                        string soundName = $"VO_{tlkID}_{(isF ? 'f' : 'm')}";
                        line.Path = $"{audioPackage}.{WwiseEventNaming.GetPlayEventName(Pcc.Game, soundName)}";
                        line.ID = tlkID.ToString();
                    }
                    line.Index = lineIdx;
                    if (Pcc.FindEntry(line.Path) is ExportEntry audio)
                    {
                        referencedSoundCues.Add(new ObjectProperty(audio.UIndex));
                        numSoundCuesAdded++;
                    }
                }
                else
                {
                    line.NameAsString = $"{lineIdx}_NonSpkr";
                }
                line.NameIndex = FaceFX.Names.FindOrAdd(line.NameAsString);

                foreach ((string name, List<FaceFXControlPoint> points) in lineSec.animSecs)
                {
                    line.AnimationNames.Add(FaceFX.Names.FindOrAdd(name));
                    line.NumKeys.Add(points.Count);
                    line.Points.AddRange(points);
                }
                lines.Add(line);

                var facefxEntry = new FaceFXLineEntry(line)
                {
                    IsMale = !isF
                };
                if (isNonSpkr)
                {
                    facefxEntry.TLKString = TLKManagerWPF.GlobalFindStrRefbyID(tlkID, Pcc);
                    facefxEntry.TLKID = tlkID;
                }

                tlkID++;
                lineIdx++;
            }
            FaceFX.Lines.AddRange(lines);
            Lines.AddRange(lineEntries);
            if (numSoundCuesAdded > 0)
            {
                CurrentLoadedExport.WriteProperty(referencedSoundCues);
            }
            CurrentLoadedExport?.WriteBinary(FaceFX.Binary);
            UpdateAnimListBox();

            MessageBox.Show(numSoundCuesAdded switch
            {
                0 => "Import complete. No matching audio exports were found; remember to add them to this export's ReferencedSoundCues array once they exist.",
                _ when numSoundCuesAdded < animCount => "Import complete. Some matching audio exports were found and added to the ReferencedSoundCues array. Add the rest once they have been created.",
                _ when numSoundCuesAdded == animCount => "Import complete. Matching audio exports for all lines were found and added to the ReferencedSoundCues array.",
                _ => throw new NotImplementedException(),
            });
        }

        private void ReAssignLineIds_Click(object sender, RoutedEventArgs e)
        {
            ReAssignLineIds();
        }

        private void AutoIndexLines_Click(object sender, RoutedEventArgs e)
        {
            AutoIndexLines();
        }

        private void AddLinesFromXML_Click(object sender, RoutedEventArgs e)
        {
            AddLinesFromXML();
        }

        private void BulkImportLinesFromXML_Click(object sender, RoutedEventArgs e)
        {
            BulkImportLinesFromXMLById();
        }

        private void BulkImportLinesFromXMLById()
        {
            if (CurrentLoadedExport == null) return;

            var ofd = new OpenFileDialog
            {
                Filter = "*.xml|*.xml",
                CheckFileExists = true,
                CustomPlaces = AppDirectories.GameCustomPlaces
            };
            if (DirectoryMemory.ShowDialog(ofd) != true)
            {
                return;
            }

            var xmlDoc = XElement.Load(ofd.FileName);
            var animations = xmlDoc.Descendants("animation_groups")
                .Descendants("animation_group")
                .Descendants("animation")
                .Select(animation => new
                {
                    Element = animation,
                    Name = animation.Attribute("name")?.Value,
                    TlkId = ExtractTlkIdFromWwiseEventName(animation.Attribute("name")?.Value ?? "")
                })
                .ToList();
            if (animations.Count == 0)
            {
                MessageBox.Show(Window.GetWindow(this), "No animations found in this XML file!");
                return;
            }

            var importableAnimations = animations.Where(animation => animation.TlkId > 0).ToList();
            if (importableAnimations.Count == 0)
            {
                MessageBox.Show(Window.GetWindow(this), "None of the XML animation names contain a TLK ID (for example, VO_17250592_m).", "No Matching IDs", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            SaveChanges();

            bool isNonSpkr = CurrentLoadedExport.ObjectName.Name.Contains("NonSpkr");
            bool isFemaleAsset = CurrentLoadedExport.ObjectName.Name.EndsWith("_F", StringComparison.OrdinalIgnoreCase);
            var missingAnimations = importableAnimations
                .Where(animation => FindLineByTlkId(animation.TlkId) == null)
                .ToList();

            string audioPackage = null;
            if (!isNonSpkr && missingAnimations.Count > 0)
            {
                var pckExp = EntrySelector.GetEntry<ExportEntry>(Window.GetWindow(this), Pcc,
                    "Select the package containing (or intended to contain) audio exports for new lines.",
                    exp => exp.ClassName is "Package");
                if (pckExp is null) return;
                audioPackage = pckExp.InstancedFullPath;
            }

            ArrayProperty<ObjectProperty> referencedSoundCues = null;
            HashSet<int> existingReferences = null;
            if (!isNonSpkr)
            {
                referencedSoundCues = CurrentLoadedExport.GetProperty<ArrayProperty<ObjectProperty>>("ReferencedSoundCues")
                                      ?? new ArrayProperty<ObjectProperty>("ReferencedSoundCues");
                existingReferences = new HashSet<int>(referencedSoundCues.Select(reference => reference.Value));
            }

            int updatedCount = 0;
            int addedCount = 0;
            int audioReferencesAdded = 0;
            foreach (var animation in importableAnimations)
            {
                FaceFXLineEntry lineEntry = FindLineByTlkId(animation.TlkId);
                if (lineEntry == null)
                {
                    bool isFemale = GetAnimationGender(animation.Name) ?? isFemaleAsset;
                    FaceFXLine line = CreateLineForXmlAnimation(animation.TlkId, animation.Name, audioPackage, isNonSpkr, isFemale);
                    lineEntry = new FaceFXLineEntry(line)
                    {
                        IsMale = !isFemale,
                        TLKID = animation.TlkId,
                        TLKString = TLKManagerWPF.GlobalFindStrRefbyID(animation.TlkId, Pcc)
                    };
                    FaceFX.Lines.Add(line);
                    Lines.Add(lineEntry);
                    addedCount++;

                    if (!isNonSpkr && Pcc.FindEntry(line.Path) is ExportEntry audio && existingReferences.Add(audio.UIndex))
                    {
                        referencedSoundCues.Add(new ObjectProperty(audio.UIndex));
                        audioReferencesAdded++;
                    }
                }
                else
                {
                    updatedCount++;
                }

                MergeXmlAnimationIntoLine(lineEntry, ReadXMLAnimation(animation.Element));
            }

            if (audioReferencesAdded > 0)
            {
                CurrentLoadedExport.WriteProperty(referencedSoundCues);
            }
            CurrentLoadedExport.WriteBinary(FaceFX.Binary);
            UpdateAnimListBox();

            int skippedCount = animations.Count - importableAnimations.Count;
            string result = $"Imported {importableAnimations.Count} XML animation(s): {updatedCount} existing line(s) updated and {addedCount} new line(s) added.";
            if (skippedCount > 0)
            {
                result += $"\nSkipped {skippedCount} animation(s) whose names did not contain a TLK ID.";
            }
            if (addedCount > audioReferencesAdded && !isNonSpkr)
            {
                result += $"\nFound and added {audioReferencesAdded} matching audio reference(s). Add references for the remaining new lines after their audio exports exist.";
            }
            MessageBox.Show(Window.GetWindow(this), result, "Bulk XML Import Complete", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private FaceFXLineEntry FindLineByTlkId(int tlkId)
        {
            string id = tlkId.ToString(CultureInfo.InvariantCulture);
            return Lines.FirstOrDefault(line => line.TLKID == tlkId
                                                || string.Equals(line.Line.ID, id, StringComparison.OrdinalIgnoreCase)
                                                || ExtractTlkIdFromWwiseEventName(line.Line.NameAsString) == tlkId);
        }

        private FaceFXLine CreateLineForXmlAnimation(int tlkId, string animationName, string audioPackage, bool isNonSpkr, bool isFemale)
        {
            string genderUpper = isFemale ? "F" : "M";
            string genderLower = isFemale ? "f" : "m";
            string lineName;
            string path = "";
            string id = "";
            int index = -1;

            if (isNonSpkr)
            {
                lineName = animationName;
            }
            else if (Pcc.Game.IsGame1())
            {
                lineName = $"FXA_{tlkId}{(isFemale ? "" : "_M")}";
                path = $"{audioPackage}.VO_{tlkId}{(isFemale ? "" : "_m")}_Play";
                id = $"{audioPackage.Replace("_N", "")}:VO_{tlkId}{(isFemale ? "" : "_m")}_Play";
                index = FaceFX.Lines.Count;
            }
            else
            {
                lineName = $"FXA_{tlkId}_{genderUpper}";
                string soundName = $"VO_{tlkId}_{genderLower}";
                path = $"{audioPackage}.{WwiseEventNaming.GetPlayEventName(Pcc.Game, soundName)}";
                id = tlkId.ToString(CultureInfo.InvariantCulture);
                index = FaceFX.Lines.Count;
            }

            return new FaceFXLine
            {
                NameIndex = FaceFX.Names.FindOrAdd(lineName),
                NameAsString = lineName,
                AnimationNames = [],
                Points = [],
                NumKeys = [],
                FadeInTime = 0.16F,
                FadeOutTime = 0.22F,
                Path = path,
                ID = id,
                Index = index
            };
        }

        private static bool? GetAnimationGender(string animationName)
        {
            if (animationName.EndsWith("_f", StringComparison.OrdinalIgnoreCase)) return true;
            if (animationName.EndsWith("_m", StringComparison.OrdinalIgnoreCase)) return false;
            return null;
        }

        private void MergeXmlAnimationIntoLine(FaceFXLineEntry lineEntry, LineSection lineSection)
        {
            FaceFXLine line = lineEntry.Line;
            var newPoints = new List<FaceFXControlPoint>();
            for (int animationIndex = 0, pointIndex = 0; animationIndex < line.AnimationNames.Count; animationIndex++)
            {
                string animationName = FaceFX.Names[line.AnimationNames[animationIndex]];
                int existingPointCount = line.NumKeys[animationIndex];
                if (lineSection.animSecs.Remove(animationName, out List<FaceFXControlPoint> importedPoints))
                {
                    newPoints.AddRange(importedPoints);
                    line.NumKeys[animationIndex] = importedPoints.Count;
                }
                else
                {
                    newPoints.AddRange(line.Points.Skip(pointIndex).Take(existingPointCount));
                }
                pointIndex += existingPointCount;
            }

            foreach ((string animationName, List<FaceFXControlPoint> importedPoints) in lineSection.animSecs)
            {
                line.AnimationNames.Add(FaceFX.Names.FindOrAdd(animationName));
                line.NumKeys.Add(importedPoints.Count);
                newPoints.AddRange(importedPoints);
            }
            lineEntry.Points = newPoints;
        }

        private void AddAudioFromFolder_Click(object sender, RoutedEventArgs e)
        {
            AddAudioFromFolder();
        }

        /// <summary>
        /// Adds FaceFX lines from WwiseEvents in a selected package folder. Gender filtering
        /// recognizes LE2's Play_*_f/m and LE3's *_f/m_Play conventions.
        /// </summary>
        private void AddAudioFromFolder()
        {
            if (CurrentLoadedExport == null) return;

            // Determine if this is a female or male FaceFX asset
            bool isFemaleAsset = CurrentLoadedExport.ObjectName.Name.EndsWith("_F", StringComparison.OrdinalIgnoreCase);
            bool isMaleAsset = CurrentLoadedExport.ObjectName.Name.EndsWith("_M", StringComparison.OrdinalIgnoreCase);

            if (!isFemaleAsset && !isMaleAsset)
            {
                MessageBox.Show("This FaceFX asset does not end with '_F' or '_M'. Cannot determine gender for audio filtering.",
                    "Error", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // Prompt user to select a folder (Package export) in the package
            var folderExport = EntrySelector.GetEntry<ExportEntry>(Window.GetWindow(this), Pcc,
                "Select the folder containing WwiseEvents:",
                exp => exp.ClassName == "Package");

            if (folderExport == null) return;

            // Get all WwiseEvents under the selected folder
            var entryTree = new EntryTree(Pcc);
            var allEntriesInFolder = entryTree.FlattenTreeOf(folderExport, includeRoot: false);
            var wwiseEvents = allEntriesInFolder
                .OfType<ExportEntry>()
                .Where(exp => exp.ClassName == "WwiseEvent")
                .ToList();

            if (wwiseEvents.Count == 0)
            {
                MessageBox.Show("No WwiseEvents found in the selected folder.", "No Events", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            // Filter WwiseEvents based on gender
            List<ExportEntry> filteredEvents;
            if (isFemaleAsset)
            {
                filteredEvents = wwiseEvents
                    .Where(e => WwiseEventNaming.IsPlayEventForGender(e.ObjectName.Name, true, e.Game))
                    .ToList();
            }
            else
            {
                filteredEvents = wwiseEvents
                    .Where(e => WwiseEventNaming.IsPlayEventForGender(e.ObjectName.Name, false, e.Game))
                    .ToList();
            }

            if (filteredEvents.Count == 0)
            {
                string genderType = isFemaleAsset ? "female" : "male";
                MessageBox.Show($"No {genderType} WwiseEvents found in the selected folder.", "No Matching Events", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            // Get or create ReferencedSoundCues property
            var referencedSoundCues = CurrentLoadedExport.GetProperty<ArrayProperty<ObjectProperty>>("ReferencedSoundCues")
                                      ?? new ArrayProperty<ObjectProperty>("ReferencedSoundCues");

            // Build a set of already referenced WwiseEvent UIndexes for quick lookup
            var existingReferences = new HashSet<int>(referencedSoundCues.Select(op => op.Value));

            int linesAdded = 0;
            int skippedDuplicates = 0;
            int lineIndex = FaceFX.Lines.Count;

            foreach (var wwiseEvent in filteredEvents)
            {
                // Check if this WwiseEvent is already in ReferencedSoundCues
                if (existingReferences.Contains(wwiseEvent.UIndex))
                {
                    skippedDuplicates++;
                    continue; // Skip - already referenced
                }

                // Extract the TLK ID from either game's WwiseEvent naming convention.
                string eventName = wwiseEvent.ObjectName.Name;
                int tlkID = ExtractTlkIdFromWwiseEventName(eventName);

                if (tlkID <= 0)
                {
                    continue; // Skip if we can't extract a valid TLK ID
                }

                // Check if a line with this TLK ID already exists
                if (Lines.Any(l => l.TLKID == tlkID))
                {
                    skippedDuplicates++;
                    continue; // Skip duplicates
                }

                // Create the line name (e.g., "FXA_123456_F" or "FXA_123456_M")
                string lineName = $"FXA_{tlkID}_{(isFemaleAsset ? "F" : "M")}";
                string lineId = tlkID.ToString();

                // Create the new FaceFX line
                var line = new FaceFXLine
                {
                    NameIndex = FaceFX.Names.FindOrAdd(lineName),
                    NameAsString = lineName,
                    AnimationNames = new List<int>(),
                    Points = new List<FaceFXControlPoint>(),
                    NumKeys = new List<int>(),
                    FadeInTime = 0.16f,
                    FadeOutTime = 0.22f,
                    Path = wwiseEvent.InstancedFullPath,
                    ID = lineId,
                    Index = lineIndex
                };

                // Add to ReferencedSoundCues and track it
                referencedSoundCues.Add(new ObjectProperty(wwiseEvent.UIndex));
                existingReferences.Add(wwiseEvent.UIndex);

                // Create the line entry for UI
                var lineEntry = new FaceFXLineEntry(line)
                {
                    IsMale = !isFemaleAsset,
                    TLKID = tlkID,
                    TLKString = TLKManagerWPF.GlobalFindStrRefbyID(tlkID, Pcc)
                };

                FaceFX.Lines.Add(line);
                Lines.Add(lineEntry);

                lineIndex++;
                linesAdded++;
            }

            if (linesAdded > 0)
            {
                // Write the ReferencedSoundCues property
                CurrentLoadedExport.WriteProperty(referencedSoundCues);

                // Save changes to the binary
                CurrentLoadedExport.WriteBinary(FaceFX.Binary);

                string message = $"Successfully added {linesAdded} line(s) from WwiseEvents.";
                if (skippedDuplicates > 0)
                {
                    message += $"\n{skippedDuplicates} duplicate(s) were skipped.";
                }
                MessageBox.Show(message, "Lines Added", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                MessageBox.Show($"No new lines were added. {skippedDuplicates} WwiseEvent(s) already have corresponding lines.",
                    "No Lines Added", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        /// <summary>
        /// Extracts the TLK ID from a WwiseEvent name.
        /// Supports either game convention as long as the name contains the numeric TLK ID.
        /// </summary>
        private static int ExtractTlkIdFromWwiseEventName(string eventName)
        {
            // Try to find a pattern like "VO_123456" or just extract digits
            var match = Regex.Match(eventName, @"VO_(\d+)", RegexOptions.IgnoreCase);
            if (match.Success && int.TryParse(match.Groups[1].Value, out int tlkId))
            {
                return tlkId;
            }

            // Fallback: try to find any sequence of 6+ digits
            match = Regex.Match(eventName, @"(\d{6,})");
            if (match.Success && int.TryParse(match.Groups[1].Value, out tlkId))
            {
                return tlkId;
            }

            return -1;
        }

        private void AutoFaceFXGeneration_Click(object sender, RoutedEventArgs e)
        {
            ShowFaceFXGenerationDialog(sender, emotionsOnly: false);
        }

        private void AddEmotionsOnly_Click(object sender, RoutedEventArgs e)
        {
            ShowFaceFXGenerationDialog(sender, emotionsOnly: true);
        }

        private FaceFXAsset ChooseEmotionPreviewRig(Window owner)
        {
            BrowseFxAsset_Click(owner, new RoutedEventArgs());
            return _fxActorForPreview;
        }

        private void ShowFaceFXGenerationDialog(object sender, bool emotionsOnly)
        {
            double initialPosition = audioPlayer.CurrentTrackPosition;
            if (sender is FrameworkElement { DataContext: FaceFXLineEntry lineEntry } && lineEntry != SelectedLineEntry)
            {
                SelectedLineEntry = lineEntry;
                initialPosition = 0;
            }
            if (SelectedLineEntry == null || SelectedLine == null)
            {
                MessageBox.Show("Please select a line first.", "No Line Selected", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // Find the audio export for this line
            var audioExport = FindVoiceStreamFromExport(SelectedLineEntry);
            audioPlayer.StopPlaying();
            animPreview.Pause();

            // Create and show the dialog
            var dialog = new Tools.FaceFXEditor.AutoFaceFXGenerator.AutoFaceFXGenerationDialog(
                FaceFX,
                SelectedLine,
                SelectedLineEntry.TLKID,
                SelectedLineEntry.TLKString,
                audioExport,
                Window.GetWindow(this),
                CurrentLoadedExport.Game,
                emotionsOnly,
                _fxActorForPreview,
                animPreview.CurrentMesh?.Export,
                ChooseEmotionPreviewRig,
                initialPosition);

            bool generated = dialog.ShowDialog() == true && dialog.WasGenerated;
            if (dialog.PreviewHeadMesh is ExportEntry previewMesh && previewMesh != animPreview.CurrentMesh?.Export)
            {
                animPreview.LoadSkeletalMesh(previewMesh);
                PreviewSkelMeshLabel = $"{Path.GetFileName(previewMesh.FileRef.FilePath)}: {previewMesh.ObjectNameString}";
            }
            if (dialog.PreviewRig is FaceFXAsset previewRig)
            {
                _fxActorForPreview = previewRig;
                PreviewFxAssetLabel = previewRig.Export?.ObjectNameString ?? PreviewFxAssetLabel;
            }
            UpdateAnimationPreview();

            if (generated)
            {
                // Write the binary directly since the generator modified the line object
                // We must do this BEFORE UpdateAnimListBox because SaveChanges reads from the UI Animations collection
                CurrentLoadedExport?.WriteBinary(FaceFX.Binary);
                
                // Refresh the UI to show the new animations
                UpdateAnimListBox();
                SelectedLineEntry.UpdateLength();
                UpdateAnimationPreview();
                
                MessageBox.Show(dialog.AddEmotionToExistingLine ? "Emotion added to the line." : "FaceFX animations generated successfully!",
                    "Generation Complete", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private void BulkGenerateFaceFX_Click(object sender, RoutedEventArgs e)
        {
            if (Lines.Count == 0)
            {
                MessageBox.Show("No lines in this FaceFX asset.", "No Lines", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // Show bulk generation options dialog
            var bulkDialog = new Tools.FaceFXEditor.AutoFaceFXGenerator.BulkFaceFXGenerationDialog(
                Lines.Count, Window.GetWindow(this), game: CurrentLoadedExport.Game,
                targetFaceFxExport: CurrentLoadedExport);
            if (bulkDialog.ShowDialog() != true || !bulkDialog.Confirmed)
                return;

            var selectedSpecies = bulkDialog.SelectedSpeciesEnum;
            var lipSyncIntensity = bulkDialog.LipSyncIntensity;
            var generateBlinkAnimation = bulkDialog.GenerateBlinkAnimation;
            var blinkFrequency = bulkDialog.BlinkFrequency;

            int successCount = 0;
            int skipCount = 0;
            int errorCount = 0;
            var errors = new List<string>();

            foreach (var lineEntry in Lines)
            {
                if (string.IsNullOrWhiteSpace(lineEntry.TLKString))
                {
                    skipCount++;
                    continue;
                }

                try
                {
                    var audioExport = FindVoiceStreamFromExport(lineEntry);

                    var options = new Tools.FaceFXEditor.AutoFaceFXGenerator.FaceFXGenerationOptions
                    {
                        Game = CurrentLoadedExport.Game,
                        CharacterType = Tools.FaceFXEditor.AutoFaceFXGenerator.CharacterType.HumanFemale,
                        Species = selectedSpecies,
                        GenerateJawAnimation = true,
                        GenerateBlinkAnimation = generateBlinkAnimation,
                        GenerateEyebrowAnimation = true,
                        GenerateHeadMovement = false,
                        LipSyncIntensity = lipSyncIntensity,
                        BlinkFrequency = blinkFrequency,
                        UseAudioAmplitude = true,
                        FxaData = null,
                        UseTextFallback = true
                    };

                    var generator = new Tools.FaceFXEditor.AutoFaceFXGenerator.FaceFXGenerator(
                        FaceFX, lineEntry.Line, lineEntry.TLKString, audioExport, options);

                    if (generator.Generate())
                    {
                        successCount++;
                        lineEntry.UpdateLength();
                    }
                    else
                    {
                        errorCount++;
                        errors.Add($"{lineEntry.Name}: {generator.LastError ?? "Unknown error"}");
                    }
                }
                catch (Exception ex)
                {
                    errorCount++;
                    errors.Add($"{lineEntry.Name}: {ex.Message}");
                }
            }

            CurrentLoadedExport?.WriteBinary(FaceFX.Binary);
            if (SelectedLineEntry != null) UpdateAnimListBox();

            string message = $"Bulk generation complete.\n\nSuccess: {successCount}\nSkipped (no TLK text): {skipCount}\nErrors: {errorCount}";
            if (errors.Count > 0 && errors.Count <= 10)
                message += "\n\nErrors:\n" + string.Join("\n", errors);
            else if (errors.Count > 10)
                message += $"\n\nFirst 10 errors:\n" + string.Join("\n", errors.Take(10));

            MessageBox.Show(message, "Bulk Generation Complete", MessageBoxButton.OK,
                errorCount > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
        }

        private void BulkDeleteMouthAnimations_Click(object sender, RoutedEventArgs e)
        {
            if (Lines.Count == 0)
            {
                MessageBox.Show("No lines in this FaceFX asset.", "No Lines", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            SaveChanges();

            int mouthAnimationCount = Lines.Sum(lineEntry => lineEntry.Line?.AnimationNames.Count(animationNameIndex =>
                IsMouthAnimation(animationNameIndex)) ?? 0);

            if (mouthAnimationCount == 0)
            {
                MessageBox.Show("No mouth animations were found.", "No Mouth Animations", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var result = MessageBox.Show(
                $"This will delete all {mouthAnimationCount} animations whose names start with m_ from all lines in this FaceFX asset.\n\n" +
                "This operation cannot be undone. Continue?",
                "Delete All Mouth Animations",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (result != MessageBoxResult.Yes)
                return;

            int affectedLineCount = 0;
            foreach (var lineEntry in Lines)
            {
                if (DeleteMouthAnimations(lineEntry) > 0)
                    affectedLineCount++;
            }

            CurrentLoadedExport?.WriteBinary(FaceFX.Binary);
            if (SelectedLineEntry != null) UpdateAnimListBox();

            MessageBox.Show($"Deleted {mouthAnimationCount} mouth animations from {affectedLineCount} lines.",
                "Mouth Animations Deleted", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void DeleteMouthAnimations_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedLineEntry?.Line == null)
                return;

            SaveChanges();

            int mouthAnimationCount = SelectedLine.AnimationNames.Count(IsMouthAnimation);
            if (mouthAnimationCount == 0)
            {
                MessageBox.Show("No mouth animations were found on this line.", "No Mouth Animations",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var result = MessageBox.Show(
                $"This will delete all {mouthAnimationCount} animations whose names start with m_ from this line.\n\n" +
                "This operation cannot be undone. Continue?",
                "Delete Mouth Animations",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (result != MessageBoxResult.Yes)
                return;

            DeleteMouthAnimations(SelectedLineEntry);
            CurrentLoadedExport?.WriteBinary(FaceFX.Binary);
            UpdateAnimListBox();

            MessageBox.Show($"Deleted {mouthAnimationCount} mouth animations from this line.",
                "Mouth Animations Deleted", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private bool IsMouthAnimation(int animationNameIndex) =>
            FaceFX.Names[animationNameIndex].StartsWith("m_", StringComparison.OrdinalIgnoreCase);

        private int DeleteMouthAnimations(FaceFXLineEntry lineEntry)
        {
            var line = lineEntry.Line;
            int deletedCount = 0;
            int pointOffset = 0;
            for (int i = 0; i < line.AnimationNames.Count;)
            {
                int keyCount = line.NumKeys[i];
                if (IsMouthAnimation(line.AnimationNames[i]))
                {
                    line.AnimationNames.RemoveAt(i);
                    line.NumKeys.RemoveAt(i);
                    line.Points.RemoveRange(pointOffset, keyCount);
                    deletedCount++;
                }
                else
                {
                    pointOffset += keyCount;
                    i++;
                }
            }

            if (deletedCount > 0)
                lineEntry.UpdateLength();

            return deletedCount;
        }

        private void BulkClearAnimations_Click(object sender, RoutedEventArgs e)
        {
            if (Lines.Count == 0)
            {
                MessageBox.Show("No lines in this FaceFX asset.", "No Lines", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var result = MessageBox.Show(
                $"This will clear ALL animations from ALL {Lines.Count} lines in this FaceFX asset.\n\n" +
                "This includes lip sync, blink, eyebrow, head movement, and all other animations.\n\n" +
                "This operation cannot be undone. Continue?",
                "Bulk Clear All Animations",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (result != MessageBoxResult.Yes)
                return;

            int clearedCount = 0;
            foreach (var lineEntry in Lines)
            {
                if (lineEntry.Line != null)
                {
                    lineEntry.Line.AnimationNames?.Clear();
                    lineEntry.Line.NumKeys?.Clear();
                    lineEntry.Line.Points?.Clear();
                    lineEntry.UpdateLength();
                    clearedCount++;
                }
            }

            CurrentLoadedExport?.WriteBinary(FaceFX.Binary);
            if (SelectedLineEntry != null) UpdateAnimListBox();

            MessageBox.Show($"Cleared all animations from {clearedCount} lines.", "Bulk Clear Complete",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void BulkDeleteAllLines_Click(object sender, RoutedEventArgs e)
        {
            if (Lines.Count == 0)
            {
                MessageBox.Show("No lines in this FaceFX asset.", "No Lines", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var result = MessageBox.Show(
                $"This will DELETE ALL {Lines.Count} lines from this FaceFX asset.\n\n" +
                "This operation cannot be undone. Continue?",
                "Bulk Delete All Lines",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (result != MessageBoxResult.Yes)
                return;

            int deletedCount = Lines.Count;
            FaceFX.Lines.Clear();
            Lines.Clear();
            SaveChanges();

            MessageBox.Show($"Deleted {deletedCount} lines.", "Bulk Delete Complete",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }

        /// <summary>
        /// Combined workflow: imports WAV files via Wwise (BulkAudioImportDialog), adds or relinks
        /// the resulting WwiseEvents as FaceFX lines, and then bulk-generates lip sync animations.
        /// LE2 stores the bank, events, and streams in the dialogue's paired _S package. LE3 keeps
        /// its established audio/int package layout beside the FaceFX asset.
        /// </summary>
        private void ImportAudioAndGenerateFaceFX_Click(object sender, RoutedEventArgs e)
        {
            RunImportAudioAndGenerateFaceFX();
        }

        private void GenerateElevenLabsAudioAndImport_Click(object sender, RoutedEventArgs e)
        {
            if (CurrentLoadedExport == null) return;

            bool isFemaleAsset = CurrentLoadedExport.ObjectName.Name.EndsWith("_F", StringComparison.OrdinalIgnoreCase);
            bool isMaleAsset = CurrentLoadedExport.ObjectName.Name.EndsWith("_M", StringComparison.OrdinalIgnoreCase);
            if (!isFemaleAsset && !isMaleAsset)
            {
                MessageBox.Show("This FaceFX asset does not end with '_F' or '_M'. Cannot determine the generated audio gender.",
                    "Gender not found", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (CurrentLoadedExport.Game != MEGame.LE2 && CurrentLoadedExport.Game != MEGame.LE3)
            {
                MessageBox.Show("ElevenLabs audio import currently supports LE2 and LE3 packages.",
                    "Unsupported game", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var seeds = Lines
                .Where(line => line.TLKID > 0)
                .Select(line => new Tools.FaceFXEditor.ElevenLabs.ElevenLabsLineSeed(line.TLKID,
                    line.TLKString ?? string.Empty))
                .ToList();
            var dialog = new Tools.FaceFXEditor.ElevenLabs.ElevenLabsGenerationDialog(
                seeds, SelectedLineEntry?.TLKID ?? -1, isFemaleAsset, Window.GetWindow(this));
            if (dialog.ShowDialog() == true && dialog.SelectedAudioFiles.Count > 0)
            {
                if (dialog.MirrorOppositeGender)
                {
                    RunImportAudioIntoMirroredFaceFXAssets(dialog.SelectedAudioFiles,
                        dialog.SelectedTextsByTlkId);
                }
                else
                {
                    RunImportAudioAndGenerateFaceFX(dialog.SelectedAudioFiles, dialog.SelectedTextsByTlkId);
                }
            }
        }

        private void RunImportAudioAndGenerateFaceFX(IEnumerable<string> initialAudioFiles = null,
            IReadOnlyDictionary<int, string> textOverrides = null)
        {
            if (CurrentLoadedExport == null) return;

            if (CurrentLoadedExport.Game != MEGame.LE2 && CurrentLoadedExport.Game != MEGame.LE3)
            {
                MessageBox.Show("This feature only supports LE2 and LE3 packages.", "Unsupported game",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // Determine gender of this FaceFX asset
            bool isFemaleAsset = CurrentLoadedExport.ObjectName.Name.EndsWith("_F", StringComparison.OrdinalIgnoreCase);
            bool isMaleAsset = CurrentLoadedExport.ObjectName.Name.EndsWith("_M", StringComparison.OrdinalIgnoreCase);

            if (!isFemaleAsset && !isMaleAsset)
            {
                MessageBox.Show("This FaceFX asset does not end with '_F' or '_M'. Cannot determine gender for audio filtering.",
                    "Error", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (!TryGetOrCreateAudioImportPackage(out var audioFolderExport, out var streamingPackageName))
            {
                return;
            }

            // Step 1: Show BulkAudioImportDialog to import WAV files
            var importDialog = new BulkAudioImportDialog(Pcc, audioFolderExport.InstancedFullPath,
                bankStreamingAudioPackageName: streamingPackageName,
                initialWavFiles: initialAudioFiles,
                isDialogueBank: Pcc.Game == MEGame.LE2)
            {
                Owner = Window.GetWindow(this)
            };

            if (importDialog.ShowDialog() != true)
                return;

            // Step 2: Add or relink only the WwiseEvents created from this import. Existing FaceFX
            // lines are deliberately included so ElevenLabs can replace their audio in-place.
            var importedEventNames = BuildImportedGenderedEventNameSet(importDialog.WavFiles, Pcc.Game);
            var affectedLines = AddAudioFromFolderExportToAsset(CurrentLoadedExport, FaceFX, audioFolderExport,
                isFemaleAsset, updateCurrentUi: true, importedEventNames);
            ApplyFaceFxTextOverrides(affectedLines, textOverrides);

            if (affectedLines.Count == 0)
            {
                MessageBox.Show("No matching FaceFX lines were added or relinked from the imported audio. Skipping FaceFX generation.",
                    "No Lines Matched", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            // Step 3: Use the existing bulk settings for the lines affected by this import.
            var bulkDialog = new Tools.FaceFXEditor.AutoFaceFXGenerator.BulkFaceFXGenerationDialog(
                affectedLines.Count, Window.GetWindow(this), game: CurrentLoadedExport.Game,
                targetFaceFxExport: CurrentLoadedExport);
            if (bulkDialog.ShowDialog() != true || !bulkDialog.Confirmed)
                return;

            var selectedSpecies = bulkDialog.SelectedSpeciesEnum;
            var lipSyncIntensity = bulkDialog.LipSyncIntensity;
            var generateBlinkAnimation = bulkDialog.GenerateBlinkAnimation;
            var blinkFrequency = bulkDialog.BlinkFrequency;

            int successCount = 0;
            int skipCount = 0;
            int errorCount = 0;
            var errors = new List<string>();

            foreach (var lineEntry in affectedLines)
            {
                if (string.IsNullOrWhiteSpace(lineEntry.TLKString))
                {
                    skipCount++;
                    continue;
                }

                try
                {
                    var audioExport = FindVoiceStreamFromExport(lineEntry);

                    var options = new Tools.FaceFXEditor.AutoFaceFXGenerator.FaceFXGenerationOptions
                    {
                        Game = CurrentLoadedExport.Game,
                        CharacterType = isFemaleAsset
                            ? Tools.FaceFXEditor.AutoFaceFXGenerator.CharacterType.HumanFemale
                            : Tools.FaceFXEditor.AutoFaceFXGenerator.CharacterType.HumanMale,
                        Species = selectedSpecies,
                        GenerateJawAnimation = true,
                        GenerateBlinkAnimation = generateBlinkAnimation,
                        GenerateEyebrowAnimation = true,
                        GenerateHeadMovement = false,
                        LipSyncIntensity = lipSyncIntensity,
                        BlinkFrequency = blinkFrequency,
                        UseAudioAmplitude = true,
                        FxaData = null,
                        UseTextFallback = true
                    };

                    var generator = new Tools.FaceFXEditor.AutoFaceFXGenerator.FaceFXGenerator(
                        FaceFX, lineEntry.Line, lineEntry.TLKString, audioExport, options);

                    if (generator.Generate())
                    {
                        successCount++;
                        lineEntry.UpdateLength();
                    }
                    else
                    {
                        errorCount++;
                        errors.Add($"{lineEntry.Name}: {generator.LastError ?? "Unknown error"}");
                    }
                }
                catch (Exception ex)
                {
                    errorCount++;
                    errors.Add($"{lineEntry.Name}: {ex.Message}");
                }
            }

            CurrentLoadedExport?.WriteBinary(FaceFX.Binary);
            if (SelectedLineEntry != null) UpdateAnimListBox();

            string message = $"Import and generation complete.\n\nLines added or relinked: {affectedLines.Count}\nFaceFX generated: {successCount}\nSkipped (no TLK text): {skipCount}\nErrors: {errorCount}";
            if (errors.Count > 0 && errors.Count <= 10)
                message += "\n\nErrors:\n" + string.Join("\n", errors);
            else if (errors.Count > 10)
                message += $"\n\nFirst 10 errors:\n" + string.Join("\n", errors.Take(10));

            MessageBox.Show(message, "Import and Generate Complete", MessageBoxButton.OK,
                errorCount > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
        }

        public void ImportAudioIntoMirroredFaceFXAssets()
        {
            RunImportAudioIntoMirroredFaceFXAssets();
        }

        private void ImportAudioIntoMirroredFaceFXAssets_Click(object sender, RoutedEventArgs e)
        {
            RunImportAudioIntoMirroredFaceFXAssets();
        }

        private void RunImportAudioIntoMirroredFaceFXAssets(IEnumerable<string> initialAudioFiles = null,
            IReadOnlyDictionary<int, string> textOverrides = null)
        {
            if (CurrentLoadedExport == null) return;

            if (CurrentLoadedExport.ClassName != "FaceFXAnimSet")
            {
                MessageBox.Show("This workflow only supports FaceFXAnimSet exports.", "Unsupported export",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (CurrentLoadedExport.Game != MEGame.LE2 && CurrentLoadedExport.Game != MEGame.LE3)
            {
                MessageBox.Show("This feature only supports LE2 and LE3 packages.", "Unsupported game",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (!TryGetPairedFaceFxExports(out var femaleExport, out var maleExport))
            {
                return;
            }

            if (!TryGetOrCreateAudioImportPackage(out var audioFolderExport, out var streamingPackageName))
            {
                return;
            }

            var importDialog = new BulkAudioImportDialog(Pcc, audioFolderExport.InstancedFullPath,
                bankStreamingAudioPackageName: streamingPackageName,
                isDialogueBank: true, generateGenderedEvents: true, allowFaceFxAssetCreation: false,
                initialWavFiles: initialAudioFiles)
            {
                Owner = Window.GetWindow(this)
            };

            if (importDialog.ShowDialog() != true)
            {
                return;
            }

            var importedEventNames = BuildImportedGenderedEventNameSet(importDialog.WavFiles, Pcc.Game);
            if (importedEventNames.Count == 0)
            {
                MessageBox.Show("No imported audio event names could be determined from the selected WAV files.",
                    "No Imported Audio", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var currentIsFemale = CurrentLoadedExport == femaleExport;
            var femaleFaceFx = currentIsFemale ? FaceFX : new FaceFXAnimSetHandler(femaleExport);
            var maleFaceFx = !currentIsFemale ? FaceFX : new FaceFXAnimSetHandler(maleExport);

            var femaleLines = AddAudioFromFolderExportToAsset(femaleExport, femaleFaceFx, audioFolderExport,
                isFemaleAsset: true, updateCurrentUi: currentIsFemale, importedEventNames);
            var maleLines = AddAudioFromFolderExportToAsset(maleExport, maleFaceFx, audioFolderExport,
                isFemaleAsset: false, updateCurrentUi: !currentIsFemale, importedEventNames);
            ApplyFaceFxTextOverrides(femaleLines, textOverrides);
            ApplyFaceFxTextOverrides(maleLines, textOverrides);

            if (femaleLines.Count == 0 && maleLines.Count == 0)
            {
                MessageBox.Show("No matching FaceFX lines were found or added from the imported audio.", "No Lines Found",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (SelectedLineEntry != null)
            {
                UpdateAnimListBox();
            }

            var message = $"Imported audio and prepared mirrored FaceFX lines.\n\nFemale lines ready: {femaleLines.Count}\nMale lines ready: {maleLines.Count}";
            var pairedDialog = new Tools.FaceFXEditor.AutoFaceFXGenerator.PairedFaceFXGenerationDialog(
                femaleLines.Count,
                maleLines.Count,
                Window.GetWindow(this),
                CurrentLoadedExport.Game,
                $"#{femaleExport.UIndex} {femaleExport.ObjectNameString}",
                $"#{maleExport.UIndex} {maleExport.ObjectNameString}")
            {
                Title = "Generate New Male and Female FaceFX Lines"
            };
            if (pairedDialog.ShowDialog() == true && pairedDialog.Confirmed)
            {
                var femaleResult = pairedDialog.Female.Generate
                    ? GenerateFaceFxForNewLines(femaleExport, femaleFaceFx, femaleLines,
                        isFemaleAsset: true, pairedDialog.Female)
                    : "skipped";
                var maleResult = pairedDialog.Male.Generate
                    ? GenerateFaceFxForNewLines(maleExport, maleFaceFx, maleLines,
                        isFemaleAsset: false, pairedDialog.Male)
                    : "skipped";

                if (SelectedLineEntry != null)
                {
                    UpdateAnimListBox();
                }

                MessageBox.Show($"{message}\n\nFaceFX generation complete.\n\nFemale: {femaleResult}\nMale: {maleResult}",
                    "Import and Generate Complete", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                MessageBox.Show(message, "Audio Imported", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private static void ApplyFaceFxTextOverrides(IEnumerable<FaceFXLineEntry> lines,
            IReadOnlyDictionary<int, string> textOverrides)
        {
            if (textOverrides == null)
            {
                return;
            }

            foreach (var line in lines)
            {
                if (textOverrides.TryGetValue(line.TLKID, out string text) && !string.IsNullOrWhiteSpace(text))
                {
                    line.TLKString = text;
                }
            }
        }

        /// <summary>
        /// Selects the game-specific audio layout. LE2 uses the dialogue's sibling _S package;
        /// LE3 preserves the original audio package with an int stream subpackage.
        /// </summary>
        private bool TryGetOrCreateAudioImportPackage(out ExportEntry audioPackage,
            out string streamingPackageName)
        {
            streamingPackageName = null;
            if (Pcc.Game == MEGame.LE2)
            {
                return TryGetOrCreateDialogueSoundPackage(out audioPackage);
            }

            audioPackage = ExportCreator.CreatePackageExport(Pcc, "audio", CurrentLoadedExport.Parent);
            ExportCreator.CreatePackageExport(Pcc, "int", audioPackage);
            streamingPackageName = "int";
            return true;
        }

        private bool TryGetOrCreateDialogueSoundPackage(out ExportEntry soundPackage)
        {
            soundPackage = null;
            IEntry dialoguePackage = CurrentLoadedExport?.Parent;
            string soundPackageName = null;

            while (dialoguePackage != null)
            {
                if (dialoguePackage.ClassName == "Package" &&
                    DialogueAudioPackageNaming.TryGetSoundPackageName(dialoguePackage.ObjectName.Name,
                        out soundPackageName))
                {
                    soundPackage = ExportCreator.CreatePackageExport(Pcc, soundPackageName,
                        dialoguePackage.Parent);
                    return true;
                }

                dialoguePackage = dialoguePackage.Parent;
            }

            MessageBox.Show(
                "Could not find the owning dialogue _D package for this FaceFX asset. Audio was not imported because its paired _S package could not be determined.",
                "Dialogue Sound Package Not Found", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        private bool TryGetPairedFaceFxExports(out ExportEntry femaleExport, out ExportEntry maleExport)
        {
            femaleExport = null;
            maleExport = null;

            var currentName = CurrentLoadedExport.ObjectName.Name;
            bool currentIsFemale = currentName.EndsWith("_F", StringComparison.OrdinalIgnoreCase);
            bool currentIsMale = currentName.EndsWith("_M", StringComparison.OrdinalIgnoreCase);

            if (!currentIsFemale && !currentIsMale)
            {
                MessageBox.Show("This FaceFX asset does not end with '_F' or '_M'. Cannot determine its paired asset.",
                    "Pair not found", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            var baseName = currentName[..^2];
            var femaleName = $"{baseName}_F";
            var maleName = $"{baseName}_M";
            var parent = CurrentLoadedExport.Parent;

            femaleExport = Pcc.Exports.FirstOrDefault(exp => exp.ClassName == "FaceFXAnimSet" && exp.Parent == parent &&
                                                             exp.ObjectName.Name.Equals(femaleName, StringComparison.OrdinalIgnoreCase));
            maleExport = Pcc.Exports.FirstOrDefault(exp => exp.ClassName == "FaceFXAnimSet" && exp.Parent == parent &&
                                                           exp.ObjectName.Name.Equals(maleName, StringComparison.OrdinalIgnoreCase));

            if (femaleExport == null || maleExport == null)
            {
                MessageBox.Show($"Could not find paired FaceFX assets under the same folder.\n\nExpected:\n{femaleName}\n{maleName}",
                    "Pair not found", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            return true;
        }

        private List<FaceFXLineEntry> AddAudioFromFolderExportToAsset(ExportEntry faceFxExport, IFaceFXBinary faceFx,
            ExportEntry folderExport, bool isFemaleAsset, bool updateCurrentUi, HashSet<string> importedEventNames)
        {
            var entryTree = new EntryTree(Pcc);
            var filteredEvents = entryTree.FlattenTreeOf(folderExport, includeRoot: false)
                .OfType<ExportEntry>()
                .Where(exp => exp.ClassName == "WwiseEvent")
                .Where(exp => importedEventNames.Contains(exp.ObjectName.Name))
                .Where(exp => WwiseEventNaming.IsPlayEventForGender(exp.ObjectName.Name, isFemaleAsset,
                    exp.Game))
                .OrderBy(exp => ExtractTlkIdFromWwiseEventName(exp.ObjectName.Name))
                .ToList();

            var affectedLines = new List<FaceFXLineEntry>();
            if (filteredEvents.Count == 0)
            {
                return affectedLines;
            }

            var props = faceFxExport.GetProperties();
            var referencedSoundCues = props.GetProp<ArrayProperty<ObjectProperty>>("ReferencedSoundCues")
                                      ?? new ArrayProperty<ObjectProperty>("ReferencedSoundCues");
            var existingReferences = new HashSet<int>(referencedSoundCues.Select(op => op.Value));
            var existingTlkIds = faceFx.Lines
                .Select(line => int.TryParse(line.ID, out var tlkId) ? tlkId : -1)
                .Where(tlkId => tlkId > 0)
                .ToHashSet();
            int lineIndex = faceFx.Lines.Count;

            foreach (var wwiseEvent in filteredEvents)
            {
                int tlkID = ExtractTlkIdFromWwiseEventName(wwiseEvent.ObjectName.Name);
                if (tlkID <= 0)
                {
                    continue;
                }

                int existingLinePosition = -1;
                FaceFXLine existingLine = null;
                for (int i = 0; i < faceFx.Lines.Count; i++)
                {
                    if (int.TryParse(faceFx.Lines[i].ID, out int existingTlkId) && existingTlkId == tlkID)
                    {
                        existingLinePosition = i;
                        existingLine = faceFx.Lines[i];
                        break;
                    }
                }

                if (existingLine != null)
                {
                    // A previous import or dialogue setup may already have created this gender's
                    // FaceFX line. Relink it to the newly imported event and include it in this
                    // generation run instead of silently dropping that gender as a duplicate.
                    int referenceIndex = existingLine.Index >= 0 ? existingLine.Index : existingLinePosition;
                    existingLine.Index = referenceIndex;
                    existingLine.Path = wwiseEvent.InstancedFullPath;
                    while (referencedSoundCues.Count <= referenceIndex)
                    {
                        referencedSoundCues.Add(new ObjectProperty(0));
                    }
                    referencedSoundCues[referenceIndex] = new ObjectProperty(wwiseEvent.UIndex);
                    existingReferences.Add(wwiseEvent.UIndex);

                    var existingLineEntry = updateCurrentUi
                        ? Lines.FirstOrDefault(entry => ReferenceEquals(entry.Line, existingLine) || entry.TLKID == tlkID)
                        : null;
                    existingLineEntry ??= new FaceFXLineEntry(existingLine);
                    existingLineEntry.IsMale = !isFemaleAsset;
                    existingLineEntry.TLKID = tlkID;
                    existingLineEntry.TLKString = TLKManagerWPF.GlobalFindStrRefbyID(tlkID, Pcc);
                    affectedLines.Add(existingLineEntry);
                    continue;
                }

                if (existingReferences.Contains(wwiseEvent.UIndex) || existingTlkIds.Contains(tlkID))
                {
                    continue;
                }

                var lineName = $"FXA_{tlkID}_{(isFemaleAsset ? "F" : "M")}";
                var line = new FaceFXLine
                {
                    NameIndex = faceFx.Names.FindOrAdd(lineName),
                    NameAsString = lineName,
                    AnimationNames = [],
                    Points = [],
                    NumKeys = [],
                    FadeInTime = 0.16f,
                    FadeOutTime = 0.22f,
                    Path = wwiseEvent.InstancedFullPath,
                    ID = tlkID.ToString(),
                    Index = lineIndex
                };

                while (referencedSoundCues.Count <= lineIndex)
                {
                    referencedSoundCues.Add(new ObjectProperty(0));
                }

                referencedSoundCues[lineIndex] = new ObjectProperty(wwiseEvent.UIndex);
                existingReferences.Add(wwiseEvent.UIndex);
                existingTlkIds.Add(tlkID);
                faceFx.Lines.Add(line);

                var lineEntry = new FaceFXLineEntry(line)
                {
                    IsMale = !isFemaleAsset,
                    TLKID = tlkID,
                    TLKString = TLKManagerWPF.GlobalFindStrRefbyID(tlkID, Pcc)
                };
                affectedLines.Add(lineEntry);

                if (updateCurrentUi)
                {
                    Lines.Add(lineEntry);
                }

                lineIndex++;
            }

            if (affectedLines.Count > 0)
            {
                props.AddOrReplaceProp(referencedSoundCues);
                faceFxExport.WriteProperties(props);
                faceFxExport.WriteBinary(faceFx.Binary);
            }

            return affectedLines;
        }

        private static HashSet<string> BuildImportedGenderedEventNameSet(IEnumerable<string> wavFiles, MEGame game)
        {
            var importedEventNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var wavFileList = wavFiles.ToList();
            var pairedGenderBases = GetBasesWithBothGenderedInputs(wavFileList, game);
            foreach (var wavPath in wavFileList)
            {
                var soundName = Path.GetFileNameWithoutExtension(wavPath);
                if (string.IsNullOrWhiteSpace(soundName))
                {
                    continue;
                }

                foreach (var genderedSoundName in GetGenderedNamesForInput(soundName, pairedGenderBases, game))
                {
                    importedEventNames.Add(WwiseEventNaming.GetPlayEventName(game, genderedSoundName));
                }
            }

            return importedEventNames;
        }

        private static string NormalizeGenderedInputName(string soundName, MEGame game)
        {
            if (game != MEGame.LE2)
            {
                return soundName;
            }

            if (soundName.StartsWith("Play_", StringComparison.OrdinalIgnoreCase))
            {
                soundName = soundName[5..];
            }
            if (soundName.EndsWith("_Play", StringComparison.OrdinalIgnoreCase))
            {
                soundName = soundName[..^5];
            }

            return soundName;
        }

        private static string StripGenderSuffix(string soundName, MEGame game)
        {
            soundName = NormalizeGenderedInputName(soundName, game);
            if (soundName.EndsWith("_m", StringComparison.OrdinalIgnoreCase) ||
                soundName.EndsWith("_f", StringComparison.OrdinalIgnoreCase))
            {
                return soundName[..^2];
            }

            return soundName;
        }

        private static IEnumerable<string> GetGenderedNamesForInput(string soundName,
            HashSet<string> pairedGenderBases, MEGame game)
        {
            var baseName = StripGenderSuffix(soundName, game);
            if (pairedGenderBases.Contains(baseName) && TryGetGenderSuffix(soundName, game, out var genderSuffix))
            {
                yield return $"{baseName}_{genderSuffix}";
                yield break;
            }

            yield return $"{baseName}_m";
            yield return $"{baseName}_f";
        }

        private static HashSet<string> GetBasesWithBothGenderedInputs(IEnumerable<string> wavFiles, MEGame game)
        {
            var genderedBases = new Dictionary<string, (bool HasMale, bool HasFemale)>(StringComparer.OrdinalIgnoreCase);

            foreach (var wavPath in wavFiles)
            {
                var soundName = Path.GetFileNameWithoutExtension(wavPath);
                if (string.IsNullOrWhiteSpace(soundName) || !TryGetGenderSuffix(soundName, game, out var genderSuffix))
                {
                    continue;
                }

                var baseName = StripGenderSuffix(soundName, game);
                genderedBases.TryGetValue(baseName, out var genders);
                if (genderSuffix == "m")
                {
                    genders.HasMale = true;
                }
                else
                {
                    genders.HasFemale = true;
                }
                genderedBases[baseName] = genders;
            }

            return genderedBases
                .Where(pair => pair.Value.HasMale && pair.Value.HasFemale)
                .Select(pair => pair.Key)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        private static bool TryGetGenderSuffix(string soundName, MEGame game, out string genderSuffix)
        {
            soundName = NormalizeGenderedInputName(soundName, game);
            if (soundName.EndsWith("_m", StringComparison.OrdinalIgnoreCase))
            {
                genderSuffix = "m";
                return true;
            }

            if (soundName.EndsWith("_f", StringComparison.OrdinalIgnoreCase))
            {
                genderSuffix = "f";
                return true;
            }

            genderSuffix = null;
            return false;
        }

        private string GenerateFaceFxForNewLines(ExportEntry faceFxExport, IFaceFXBinary faceFx,
            List<FaceFXLineEntry> newLines, bool isFemaleAsset,
            Tools.FaceFXEditor.AutoFaceFXGenerator.PairedFaceFXGenerationTarget settings)
        {
            if (newLines.Count == 0)
            {
                return "0 new lines";
            }

            int successCount = 0;
            int skipCount = 0;
            int errorCount = 0;
            var errors = new List<string>();

            foreach (var lineEntry in newLines)
            {
                if (string.IsNullOrWhiteSpace(lineEntry.TLKString))
                {
                    skipCount++;
                    continue;
                }

                try
                {
                    var audioExport = FindVoiceStreamFromExport(faceFxExport, lineEntry);
                    var options = new Tools.FaceFXEditor.AutoFaceFXGenerator.FaceFXGenerationOptions
                    {
                        Game = faceFxExport.Game,
                        CharacterType = isFemaleAsset
                            ? Tools.FaceFXEditor.AutoFaceFXGenerator.CharacterType.HumanFemale
                            : Tools.FaceFXEditor.AutoFaceFXGenerator.CharacterType.HumanMale,
                        Species = settings.SelectedSpeciesEnum,
                        GenerateJawAnimation = true,
                        GenerateBlinkAnimation = settings.GenerateBlinkAnimation,
                        GenerateEyebrowAnimation = true,
                        GenerateHeadMovement = false,
                        LipSyncIntensity = settings.LipSyncIntensity,
                        BlinkFrequency = settings.BlinkFrequency,
                        UseAudioAmplitude = true,
                        FxaData = null,
                        UseTextFallback = true
                    };

                    var generator = new Tools.FaceFXEditor.AutoFaceFXGenerator.FaceFXGenerator(
                        faceFx, lineEntry.Line, lineEntry.TLKString, audioExport, options);

                    if (generator.Generate())
                    {
                        successCount++;
                        lineEntry.UpdateLength();
                    }
                    else
                    {
                        errorCount++;
                        errors.Add($"{lineEntry.Name}: {generator.LastError ?? "Unknown error"}");
                    }
                }
                catch (Exception ex)
                {
                    errorCount++;
                    errors.Add($"{lineEntry.Name}: {ex.Message}");
                }
            }

            faceFxExport.WriteBinary(faceFx.Binary);

            var result = $"Success {successCount}, skipped {skipCount}, errors {errorCount}";
            if (errors.Count > 0)
            {
                System.Diagnostics.Debug.WriteLine($"FaceFX mirrored import generation errors for {faceFxExport.InstancedFullPath}: {string.Join("; ", errors.Take(10))}");
            }

            return result;
        }

        internal static ExportEntry FindVoiceStreamFromExport(ExportEntry faceFxExport, FaceFXLineEntry selectedLine)
        {
            if (faceFxExport?.Game.IsGame1() == true)
                return FindSoundNodeWaveFromExport(faceFxExport, selectedLine);

            if (faceFxExport == null || selectedLine == null || selectedLine.TLKID <= 0)
            {
                return null;
            }

            string genderedSoundName = $"VO_{selectedLine.TLKID:D6}_{(selectedLine.IsMale ? "m" : "f")}";
            string expectedEventName = WwiseEventNaming.GetPlayEventName(faceFxExport.Game, genderedSoundName);
            var wwiseEventExport = faceFxExport.FileRef.Exports.FirstOrDefault(export =>
                export.ClassName == "WwiseEvent" &&
                export.ObjectName.Name.Equals(expectedEventName, StringComparison.OrdinalIgnoreCase));

            // Imported packages may use a longer VO prefix or predate the centralized naming helper.
            wwiseEventExport ??= faceFxExport.FileRef.Exports.FirstOrDefault(export =>
                export.ClassName == "WwiseEvent" &&
                WwiseEventNaming.IsPlayEventForGender(export.ObjectName.Name, !selectedLine.IsMale,
                    faceFxExport.Game) &&
                export.ObjectName.Name.Contains(selectedLine.TLKID.ToString(CultureInfo.InvariantCulture),
                    StringComparison.OrdinalIgnoreCase));

            List<ExportEntry> eventStreams = wwiseEventExport == null
                ? []
                : GetWwiseStreamsForEvent(faceFxExport.FileRef, wwiseEventExport);
            var match = FindMatchingVoiceStream(eventStreams, selectedLine.TLKID, selectedLine.IsMale);
            if (match != null)
            {
                return match;
            }

            // LE2 stores relationships in properties rather than LE3's binary links, and older
            // imports may not have populated either representation. Search package streams as a
            // compatibility fallback. Legacy embedded LE2 banks legitimately have no stream export;
            // callers then use their existing text/duration fallback for FaceFX generation. New
            // bulk imports are streamed and resolve through the event's References property above.
            return FindMatchingVoiceStream(
                faceFxExport.FileRef.Exports.Where(export => export.ClassName == "WwiseStream"),
                selectedLine.TLKID, selectedLine.IsMale);
        }

        private static ExportEntry FindMatchingVoiceStream(IEnumerable<ExportEntry> possibleStreams, int tlkId,
            bool isMale)
        {
            var streams = possibleStreams.ToList();
            string numericName = $"{tlkId:D8}";
            string gender = isMale ? "m" : "f";
            string genderedName = $"{numericName}_{gender}";
            string underscoredName = $"_{tlkId}_";
            string genderedUnderscoredName = $"{underscoredName}{gender}";

            return streams.FirstOrDefault(stream => stream.ObjectName.Name.Contains(genderedName,
                       StringComparison.InvariantCultureIgnoreCase))
                   ?? streams.FirstOrDefault(stream => stream.ObjectName.Name.Contains(genderedUnderscoredName,
                       StringComparison.InvariantCultureIgnoreCase))
                   ?? streams.FirstOrDefault(stream => stream.ObjectName.Name.Contains(numericName,
                       StringComparison.InvariantCultureIgnoreCase))
                   ?? streams.FirstOrDefault(stream => stream.ObjectName.Name.Contains(underscoredName,
                       StringComparison.InvariantCultureIgnoreCase));
        }

        private static ExportEntry FindSoundNodeWaveFromExport(ExportEntry faceFxExport, FaceFXLineEntry selectedLine)
        {
            FaceFXLine line = selectedLine?.Line;
            if (faceFxExport == null || line == null || string.IsNullOrEmpty(line.ID))
                return null;

            // LE1 FaceFX lines reference SoundNodeWave exports by their FaceFX ID rather
            // than through a WwiseEvent. Female line names use the TLK ID as the object
            // instance number, while male line IDs include the gender suffix directly.
            bool isMale = line.NameAsString?.EndsWith("_M", StringComparison.OrdinalIgnoreCase) == true;
            IEnumerable<IEntry> references;
            if (isMale)
            {
                references = faceFxExport.FileRef.FindUsagesOfName(line.ID)
                    .Where(entry => string.Equals(line.ID, entry.Key.ObjectName.Instanced,
                        StringComparison.OrdinalIgnoreCase))
                    .Select(entry => entry.Key);
            }
            else
            {
                string referenceName = line.ID.Replace($"_{selectedLine.TLKID}", "");
                references = faceFxExport.FileRef.FindUsagesOfName(referenceName)
                    .Where(entry => entry.Key.ObjectName.Number == selectedLine.TLKID + 1)
                    .Select(entry => entry.Key);
            }

            return references.OfType<ExportEntry>()
                .FirstOrDefault(entry => entry.ClassName == "SoundNodeWave");
        }

        /// <summary>
        /// Adds FaceFX lines from WwiseEvents found under a specific package export.
        /// This is the programmatic equivalent of <see cref="AddAudioFromFolder"/> but
        /// skips the folder-selection dialog and operates on the given export directly.
        /// Appends to existing lines without removing them.
        /// </summary>
        /// <returns>Number of lines added.</returns>
        private int AddAudioFromFolderExport(ExportEntry folderExport, bool isFemaleAsset)
        {
            // Get all WwiseEvents under the folder
            var entryTree = new EntryTree(Pcc);
            var allEntriesInFolder = entryTree.FlattenTreeOf(folderExport, includeRoot: false);
            var wwiseEvents = allEntriesInFolder
                .OfType<ExportEntry>()
                .Where(exp => exp.ClassName == "WwiseEvent")
                .ToList();

            if (wwiseEvents.Count == 0)
                return 0;

            // Filter WwiseEvents based on gender
            List<ExportEntry> filteredEvents;
            if (isFemaleAsset)
            {
                filteredEvents = wwiseEvents
                    .Where(ev => WwiseEventNaming.IsPlayEventForGender(ev.ObjectName.Name, true, ev.Game))
                    .ToList();
            }
            else
            {
                filteredEvents = wwiseEvents
                    .Where(ev => WwiseEventNaming.IsPlayEventForGender(ev.ObjectName.Name, false, ev.Game))
                    .ToList();
            }

            if (filteredEvents.Count == 0)
                return 0;

            // Get or create ReferencedSoundCues property
            var referencedSoundCues = CurrentLoadedExport.GetProperty<ArrayProperty<ObjectProperty>>("ReferencedSoundCues")
                                      ?? new ArrayProperty<ObjectProperty>("ReferencedSoundCues");

            var existingReferences = new HashSet<int>(referencedSoundCues.Select(op => op.Value));

            int linesAdded = 0;
            int lineIndex = FaceFX.Lines.Count;

            foreach (var wwiseEvent in filteredEvents)
            {
                if (existingReferences.Contains(wwiseEvent.UIndex))
                    continue;

                string eventName = wwiseEvent.ObjectName.Name;
                int tlkID = ExtractTlkIdFromWwiseEventName(eventName);

                if (tlkID <= 0)
                    continue;

                if (Lines.Any(l => l.TLKID == tlkID))
                    continue;

                string lineName = $"FXA_{tlkID}_{(isFemaleAsset ? "F" : "M")}";
                string lineId = tlkID.ToString();

                var line = new FaceFXLine
                {
                    NameIndex = FaceFX.Names.FindOrAdd(lineName),
                    NameAsString = lineName,
                    AnimationNames = new List<int>(),
                    Points = new List<FaceFXControlPoint>(),
                    NumKeys = new List<int>(),
                    FadeInTime = 0.16f,
                    FadeOutTime = 0.22f,
                    Path = wwiseEvent.InstancedFullPath,
                    ID = lineId,
                    Index = lineIndex
                };

                referencedSoundCues.Add(new ObjectProperty(wwiseEvent.UIndex));
                existingReferences.Add(wwiseEvent.UIndex);

                var lineEntry = new FaceFXLineEntry(line)
                {
                    IsMale = !isFemaleAsset,
                    TLKID = tlkID,
                    TLKString = TLKManagerWPF.GlobalFindStrRefbyID(tlkID, Pcc)
                };

                FaceFX.Lines.Add(line);
                Lines.Add(lineEntry);

                lineIndex++;
                linesAdded++;
            }

            if (linesAdded > 0)
            {
                CurrentLoadedExport.WriteProperty(referencedSoundCues);
                CurrentLoadedExport.WriteBinary(FaceFX.Binary);
            }

            return linesAdded;
        }
    }

    public class Animation : NotifyPropertyChangedBase
    {
        private string _name;
        public string Name
        {
            get => _name;
            set => SetProperty(ref _name, value);
        }

        private LinkedList<CurvePoint> _points;
        public LinkedList<CurvePoint> Points
        {
            get => _points;
            set => SetProperty(ref _points, value);
        }

        private bool _isReferenceAnim = false;
        public bool IsReferenceAnim
        {
            get => _isReferenceAnim;
            set => SetProperty(ref _isReferenceAnim, value);
        }

        public Curve ToCurve(Action SaveChanges)
        {
            return new Curve(Name, Points) { SaveChanges = SaveChanges };
        }
    }

    /// <summary>
    /// UI wrapper for FaceFXLine
    /// </summary>
    public class FaceFXLineEntry : NotifyPropertyChangedBase
    {
        private FaceFXLine _line;
        public FaceFXLine Line
        {
            get => _line;
            set => SetProperty(ref _line, value);
        }

        public string Name => _line.NameAsString;

        private string _tlkString;
        public string TLKString
        {
            get => _tlkString;
            set => SetProperty(ref _tlkString, value);
        }

        private float _length;
        public float Length
        {
            get => _length;
            set => SetProperty(ref _length, value);
        }

        private string _lengthAsString;
        public string LengthAsString
        {
            get => _lengthAsString;
            set => SetProperty(ref _lengthAsString, value);
        }

        public List<FaceFXControlPoint> Points
        {
            get => Line?.Points;
            set
            {
                if (Line != null)
                {
                    Line.Points = value;
                    OnPropertyChanged(nameof(Line));
                    UpdateLength();
                }
            }
        }

        /// <summary>
        /// The ID of the TLK, which is used for some lookups by name
        /// </summary>
        public int TLKID { get; set; }
        /// <summary>
        /// If the line is _M or _F
        /// </summary>
        public bool IsMale { get; set; }

        public FaceFXLineEntry(FaceFXLine faceFX)
        {
            Line = faceFX;
            UpdateLength();
        }

        public void UpdateLength()
        {
            if (Line == null || Line.Points.Count == 0)
            {
                Length = 0f;
            }
            else
            {
                Length = Line.Points.Max((l) => l.time);
            }
            LengthAsString = TimeSpan.FromSeconds(Length).ToString(@"mm\:ss\:fff");
        }
    }
}
