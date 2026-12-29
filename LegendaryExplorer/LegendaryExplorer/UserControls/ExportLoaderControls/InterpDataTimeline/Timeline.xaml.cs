using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shapes;
using LegendaryExplorer.Dialogs;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.Tools.InterpEditor;
using LegendaryExplorer.Tools.PackageEditor;
using LegendaryExplorer.Tools.TlkManagerNS;
using LegendaryExplorerCore.Gammtek.Extensions.Collections.Generic;
using LegendaryExplorerCore.Matinee;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using MessageBox = LegendaryExplorer.SharedUI.ThemedMessageBox;
using Point = System.Windows.Point;

namespace LegendaryExplorer.UserControls.ExportLoaderControls
{
    /// <summary>
    /// Interaction logic for Timeline.xaml
    /// </summary>
    public partial class Timeline : ExportLoaderControl
    {
        /// <summary>
        /// Zoom scale thresholds and their corresponding timeline guide-line intervals (in seconds).
        /// Each entry is (minScale, lineSpacingInSeconds). Checked in order from highest to lowest scale.
        /// </summary>
        private static readonly (double MinScale, double Spacing)[] GuideLineIntervals =
        {
            (1400, 0.05),
            (400, 0.1),
            (200, 0.25),
            (110, 0.5),
            (35, 1),
            (7, 5),
        };

        private const double DefaultGuideLineSpacing = 10;
        private const double DefaultScale = 100.0;
        private const double DefaultOffset = 1.0;
        internal const double MinScale = 1.0;
        internal const double MaxScale = 50000.0;
        private const int MaxGuideLines = 500;
        private float? _playheadTime;
        public override bool CanParse(ExportEntry exportEntry) => CanParseStatic(exportEntry);

        public static bool CanParseStatic(ExportEntry exportEntry) => exportEntry?.ClassName == "InterpData";

        public override void LoadExport(ExportEntry exportEntry)
        {
            CurrentLoadedExport = exportEntry;
            LoadGroups();
        }

        public override void UnloadExport()
        {
            ClearPlayhead();
            CurrentLoadedExport = null;
            InterpData?.Dispose();
            InterpData = null;
            InterpGroups.ClearEx();
            LineStrRef = string.Empty;
            ResetView();
        }

        private double _scale;

        public double Scale
        {
            get => _scale;
            set => SetProperty(ref _scale, value);
        }

        private double _offset;

        public double Offset
        {
            get => _offset;
            set => SetProperty(ref _offset, value);
        }

        private string _lineStrRef;
        public string LineStrRef
        {
            get => _lineStrRef;
            set => SetProperty(ref _lineStrRef, value);
        }

        public event Action<ExportEntry> SelectionChanged;
        public bool HasSelection(object obj) { return MatineeTree.SelectedItem != null; }
        public bool HasData(object obj) { return CurrentLoadedExport != null; }
        public InterpData InterpData { get; private set; }
        public ObservableCollectionExtended<InterpGroup> InterpGroups { get; } = [];

        public Timeline() : base("Timeline")
        {
            LoadCommands();
            InitializeComponent();
            ResetView();
        }

        public ICommand OpenSelection { get; set; }
        public ICommand OpenInterpData { get; set; }
        public ICommand AddInterpGroupCmd { get; set; }
        public ICommand AddTrackCmd { get; set; }
        public ICommand RenameTrackCommand { get; set; }
        public ICommand InsertKeyCmd { get; set; }
        public ICommand GenerateCameraPresetsCmd { get; set; }
        public ICommand AdjustSelectedTimeOffsetsCommand { get; set; }
        public ICommand AdjustInterpDataTimeOffsetsCommand { get; set; }
        public ICommand SetGroupActorCmd { get; set; }

        public event Action<InterpGroup> SetGroupActorRequested;
        public Func<CameraOrigin?> ViewportCameraOriginProvider { get; set; }
        public Action<GeneratedCameraKey> CameraPreviewRequested { get; set; }

        private bool _isLevelEditorConnected;
        public bool IsLevelEditorConnected
        {
            get => _isLevelEditorConnected;
            set => SetProperty(ref _isLevelEditorConnected, value);
        }

        private void LoadCommands()
        {
            OpenSelection = new RelayCommand(OpenInToolkit, HasSelection);
            OpenInterpData = new RelayCommand(OpenInToolkit, HasData);
            AddInterpGroupCmd = new RelayCommand(AddInterpGroup, CanAddInterpGroup);
            AddTrackCmd = new GenericCommand(AddTrack, CanAddTrack);
            RenameTrackCommand = new GenericCommand(RenameTrack, CanRenameTrack);
            InsertKeyCmd = new GenericCommand(InsertKeyAtTime, () => MatineeTree.SelectedItem is InterpTrack);
            GenerateCameraPresetsCmd = new GenericCommand(GenerateCameraPresets,
                () => MatineeTree.SelectedItem is InterpTrackMove or InterpTrackDirector);
            AdjustSelectedTimeOffsetsCommand = new GenericCommand(AdjustSelectedTimeOffsets, CanAdjustSelectedTimeOffsets);
            AdjustInterpDataTimeOffsetsCommand = new GenericCommand(AdjustInterpDataTimeOffsets, () => HasData(null));
            SetGroupActorCmd = new RelayCommand(obj => { if (obj is InterpGroup g) SetGroupActorRequested?.Invoke(g); });
        }

        private void GenerateCameraPresets()
        {
            if (MatineeTree.SelectedItem is InterpTrackDirector directorTrack)
            {
                if (CameraPresetDialog.GenerateForDirector(
                        Window.GetWindow(this),
                        directorTrack.Export,
                        () => ViewportCameraOriginProvider?.Invoke(),
                        CameraPreviewRequested))
                {
                    LoadGroups();
                }
                return;
            }

            if (MatineeTree.SelectedItem is not InterpTrackMove track)
            {
                return;
            }

            float currentTime = (Window.GetWindow(this) as InterpEditorWindow)?.CurrentTime ?? 0;
            if (CameraPresetDialog.GenerateForTrack(
                Window.GetWindow(this),
                track.Export,
                currentTime,
                () => ViewportCameraOriginProvider?.Invoke(),
                CameraPreviewRequested))
            {
                track.LoadTrack();
            }
        }

        private void AdjustSelectedTimeOffsets()
        {
            switch (MatineeTree.SelectedItem)
            {
                case InterpTrack track:
                    AdjustTimeOffsets(track.ShiftKeyTimes, "Adjust InterpTrack Time Offsets", track.Export);
                    break;
                case InterpGroup group:
                    AdjustTimeOffsets(timeOffset => InterpTrack.ShiftTimePropertiesUnderExport(group.Export, timeOffset), "Adjust InterpGroup Time Offsets", group.Export);
                    break;
            }
        }

        private bool CanAdjustSelectedTimeOffsets() => MatineeTree?.SelectedItem is InterpTrack or InterpGroup;

        private void AdjustInterpDataTimeOffsets()
        {
            if (InterpData is not null)
            {
                AdjustTimeOffsets(timeOffset => InterpTrack.ShiftTimePropertiesUnderExport(CurrentLoadedExport, timeOffset), "Adjust InterpData Time Offsets");
            }
        }

        private void AdjustTimeOffsets(Func<float, int> shiftAction, string title, ExportEntry exportToReselect = null)
        {
            var dialog = new ShiftInterpTrackDialog(includeTimeOffset: true, includeAnchorObjectMoves: false, title, includeSpatialOffsets: false)
            {
                Owner = Window.GetWindow(this)
            };

            if (dialog.ShowDialog() != true)
            {
                return;
            }

            shiftAction(dialog.Parameters.TimeOffset);
            LoadGroups();

            if (exportToReselect is not null)
            {
                SelectExport(exportToReselect);
            }
        }

        private void AddTrack()
        {
            if (MatineeTree.SelectedItem is InterpGroup group)
            {
                if (ClassPickerDlg.GetClass(this, MatineeHelper.GetInterpTracks(Pcc.Game), "Choose Track to Add", "Add") is ClassInfo info)
                {
                    ExportEntry trackExport = MatineeHelper.AddNewTrackToGroup(group.Export, info.ClassName);
                    MatineeHelper.AddDefaultPropertiesToTrack(trackExport);
                }
            }
        }

        private bool CanAddTrack() => MatineeTree.SelectedItem is InterpGroup;

        public void InsertKeyAtTime()
        {
            if (MatineeTree.SelectedItem is InterpTrack track)
            {
                string result = PromptDialog.Prompt(this, "Enter time for new key:", "Insert Key");
                if (!string.IsNullOrEmpty(result)
                    && (float.TryParse(result, NumberStyles.Float, CultureInfo.CurrentCulture, out float time)
                        || float.TryParse(result, NumberStyles.Float, CultureInfo.InvariantCulture, out time))
                    && float.IsFinite(time))
                {
                    track.InsertKey(time);
                }
            }
            else
            {
                MessageBox.Show("Select a track in the timeline first.", "Insert Key", MessageBoxButton.OK);
            }
        }

        public void RenameTrack()
        {
            if (MatineeTree.SelectedItem is InterpGroup group)
            {
                var groupNameProp = group.Export.GetProperty<NameProperty>("GroupName") ?? new NameProperty("GroupName");
                var result = SelectOrAddNamePromptDialog.Prompt(this, "Rename Group:", "Rename InterpGroup", Pcc,
                    out var newGroupName, groupNameProp.Value);

                if (!result || newGroupName == groupNameProp.Value) return;
                if (newGroupName == NameReference.None || newGroupName == "")
                {
                    group.Export.RemoveProperty("GroupName");
                    group.GroupName = group.Export.ObjectName.Instanced;
                }
                else
                {
                    groupNameProp.Value = newGroupName;
                    group.Export.WriteProperty(groupNameProp);
                    group.GroupName = newGroupName.Instanced;
                }
            }
            else if (MatineeTree.SelectedItem is InterpTrack track)
            {
                var newTitle = PromptDialog.Prompt(this, "Rename Track:", "Rename InterpTrack", track.TrackTitle);
                if (newTitle is null || newTitle == track.TrackTitle) return;
                if (newTitle != "")
                {
                    track.Export.WriteProperty(new StrProperty(newTitle, "TrackTitle"));
                    track.TrackTitle = newTitle;
                }
                else // Hitting 'OK' on an empty string removes the name
                {
                    track.Export.RemoveProperty("TrackTitle");
                    track.TrackTitle = track.Export.ObjectName.Instanced;
                }
            }
        }

        public bool CanRenameTrack() => MatineeTree.SelectedItem is InterpGroup or InterpTrack;

        private void AddInterpGroup(object obj)
        {
            if (CanAddInterpGroup(obj))
            {
                if (obj is "Director")
                {
                    MatineeHelper.AddNewGroupDirectorToInterpData(CurrentLoadedExport);
                }
                else if (PromptDialog.Prompt(this, "Name of InterpGroup:") is string groupName)
                {
                    MatineeHelper.AddNewGroupToInterpData(CurrentLoadedExport, groupName);
                }
            }
        }

        private bool CanAddInterpGroup(object obj)
        {
            if (CurrentLoadedExport is null)
            {
                return false;
            }
            return obj is not "Director" || InterpGroups.All(g => g.Export.ClassName != "InterpGroupDirector");
        }

        private void OpenInToolkit(object obj)
        {
            var command = obj as string;
            if (CurrentLoadedExport != null)
            {
                ExportEntry exportEntry = CurrentLoadedExport;
                if (command == "Track")
                {
                    switch (MatineeTree.SelectedItem)
                    {
                        case InterpGroup group:
                            exportEntry = group.Export;
                            break;
                        case InterpTrack track:
                            exportEntry = track.Export;
                            break;
                    }
                }

                var packEd = new PackageEditorWindow();
                packEd.Show();
                packEd.LoadPackage(Pcc, exportEntry.UIndex);
            }
        }

        private void LoadGroups()
        {
            InterpData?.Dispose();
            InterpData = CurrentLoadedExport != null ? new InterpData(CurrentLoadedExport) : null;
            if (InterpData != null)
            {
                InterpGroups.ReplaceAll(InterpData.Groups);
            }
            else
            {
                InterpGroups.ClearEx();
            }

            UpdateLineStrRef();
            FitToView();
        }

        private void UpdateLineStrRef()
        {
            int? strRef = InterpGroups.Select(g => g.TryGetStrRefId()).FirstOrDefault(id => id != null);
            if (strRef != null)
            {
                var me1PackageOrNull = CurrentLoadedExport?.Game.IsGame1() ?? false ? CurrentLoadedExport?.FileRef : null;
                LineStrRef = TLKManagerWPF.GlobalFindStrRefbyID(strRef.GetValueOrDefault(), CurrentLoadedExport?.Game ?? MEGame.ME3, me1PackageOrNull);
            }
            else
            {
                LineStrRef = string.Empty;
            }
        }

        /// <summary>
        /// Sets Scale and Offset so that all keys fit within the visible timeline area.
        /// Falls back to default view if there are no keys.
        /// </summary>
        private void FitToView()
        {
            float firstKey = float.PositiveInfinity;
            float lastKey = float.NegativeInfinity;
            bool hasKeys = false;
            foreach (var group in InterpGroups)
            {
                foreach (var track in group.Tracks)
                {
                    foreach (var key in track.Keys)
                    {
                        if (!float.IsFinite(key.Time)) continue;
                        hasKeys = true;
                        if (key.Time < firstKey) firstKey = key.Time;
                        if (key.Time > lastKey) lastKey = key.Time;
                    }
                }
            }

            if (!hasKeys)
            {
                ResetView();
                return;
            }

            double timeSpan = lastKey - firstKey;

            double width = Guide.ActualWidth;
            if (width <= 0) width = 800; // fallback if not yet rendered

            if (timeSpan <= 0)
            {
                // Single key or all keys at the same time — center on it
                Scale = DefaultScale;
                Offset = -firstKey + width / (2 * Scale);
            }
            else
            {
                double padding = timeSpan * 0.1;
                Scale = Math.Clamp(width / (timeSpan + 2 * padding), MinScale, MaxScale);
                Offset = -firstKey + padding;
            }

            DrawGuideLines();
            UpdatePlayheadPosition();
        }

        public void RefreshInterpData(ExportEntry changedExport, PackageChange change)
        {
            if (CurrentLoadedExport is null || changedExport is null)
            {
                return;
            }

            if (changedExport.ClassName is "InterpGroup" or "InterpGroupDirector")
            {
                if (change is PackageChange.ExportAdd)
                {
                    if (InterpGroups.All(g => g.Export != changedExport))
                    {
                        var addedGroup = new InterpGroup(changedExport) { Parent = InterpData };
                        InterpData?.Groups.Add(addedGroup);
                        InterpGroups.Add(addedGroup);
                    }
                }
                else if (InterpGroups.FirstOrDefault(g => g.Export == changedExport) is InterpGroup group)
                {
                    int idx = InterpGroups.IndexOf(group);
                    InterpGroups.RemoveAt(idx);
                    var newGroup = new InterpGroup(changedExport)
                    {
                        Parent = InterpData,
                        IsExpanded = group.IsExpanded,
                        IsSelected = group.IsSelected
                    };
                    InterpGroups.Insert(idx, newGroup);
                    if (InterpData is not null)
                    {
                        int dataIdx = InterpData.Groups.IndexOf(group);
                        if (dataIdx >= 0)
                        {
                            InterpData.Groups[dataIdx] = newGroup;
                        }
                        else
                        {
                            InterpData.Groups.Add(newGroup);
                        }
                    }
                    UpdateLineStrRef();
                }
                else
                {
                    LoadGroups();
                }
            }
            else
            {
                foreach (InterpGroup interpGroup in InterpGroups)
                {
                    if (changedExport.Parent == interpGroup.Export)
                    {
                        // export is a child of this group
                        if (interpGroup.Tracks.FirstOrDefault(x => x.Export == changedExport) is InterpTrack track)
                        {
                            track.RefreshTrackTitle();
                            track.LoadTrack(); //reload
                        }
                        else
                        {
                            interpGroup.RefreshTracks();
                        }
                        UpdateLineStrRef();
                        break;
                    }
                }
            }
        }

        /// <summary>
        /// Selects an export in the timeline tree by matching UIndex against groups and tracks.
        /// </summary>
        public void SelectExport(ExportEntry export)
        {
            if (export is null) return;
            foreach (var group in InterpGroups)
            {
                if (group.Export.UIndex == export.UIndex)
                {
                    bool wasSelected = group.IsSelected;
                    group.IsSelected = true;
                    group.IsExpanded = true;
                    if (wasSelected)
                    {
                        SelectionChanged?.Invoke(group.Export);
                    }
                    return;
                }

                foreach (var track in group.Tracks)
                {
                    if (track.Export.UIndex == export.UIndex)
                    {
                        bool wasSelected = track.IsSelected;
                        group.IsExpanded = true;
                        track.IsSelected = true;
                        if (wasSelected)
                        {
                            SelectionChanged?.Invoke(track.Export);
                        }
                        return;
                    }
                }
            }
        }

        private void TreeView_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            switch (e.NewValue)
            {
                case InterpGroup group:
                    SelectionChanged?.Invoke(group.Export);
                    break;
                case InterpTrack track:
                    SelectionChanged?.Invoke(track.Export);
                    break;
            }
        }

        private void ResetView()
        {
            Scale = DefaultScale;
            Offset = DefaultOffset;
            DrawGuideLines();
            UpdatePlayheadPosition();
        }

        internal static double ComputeClampedScale(double currentScale, int wheelDelta)
        {
            if (!double.IsFinite(currentScale) || currentScale <= 0)
            {
                currentScale = DefaultScale;
            }
            double zoomFactor = Math.Pow(1.12, wheelDelta / 120.0);
            return Math.Clamp(currentScale * zoomFactor, MinScale, MaxScale);
        }

        private void DrawGuideLines()
        {
            Guide.Children.Clear();

            double width = Guide.ActualWidth;
            if (width <= 0 || !double.IsFinite(Scale) || Scale <= 0 || !double.IsFinite(Offset))
            {
                return;
            }

            double ToPosition(double time) => (time + Offset) * Scale;
            double ToTime(double position) => position / Scale - Offset;

            double lineSpacing = DefaultGuideLineSpacing;
            foreach (var (minScale, spacing) in GuideLineIntervals)
            {
                if (Scale > minScale)
                {
                    lineSpacing = spacing;
                    break;
                }
            }

            double rawLineCount = Math.Ceiling(width / Scale / lineSpacing) + 1;
            if (!double.IsFinite(rawLineCount) || rawLineCount <= 0)
            {
                return;
            }

            if (rawLineCount > MaxGuideLines)
            {
                double multiplier = Math.Ceiling(rawLineCount / MaxGuideLines);
                lineSpacing *= multiplier;
                rawLineCount = Math.Ceiling(width / Scale / lineSpacing) + 1;
            }

            int numLines = Math.Min((int)rawLineCount, MaxGuideLines);
            double firstLinePos = (Math.Ceiling(ToTime(0) / lineSpacing) - 1) * lineSpacing;
            for (int i = 0; i < numLines; i++)
            {
                double linepos = firstLinePos + lineSpacing * i;
                double x = ToPosition(linepos);
                var line = new Line();
                Canvas.SetLeft(line, x);
                Guide.Children.Add(line);

                var label = new Label();
                Canvas.SetLeft(label, x);
                Canvas.SetBottom(label, 0);
                label.Content = linepos.ToString("0.00");
                Guide.Children.Add(label);
            }
        }

        #region Scrolling and Dragging

        private void OnScroll(object sender, MouseWheelEventArgs e)
        {
            double width = Guide.ActualWidth;
            if (width <= 0 || !double.IsFinite(Scale) || Scale <= 0)
            {
                e.Handled = true;
                return;
            }

            double oldScale = Scale;
            double newScale = ComputeClampedScale(oldScale, e.Delta);
            if (Math.Abs(newScale - oldScale) <= double.Epsilon)
            {
                e.Handled = true;
                return;
            }

            double mouseX = e.GetPosition(Guide).X;
            double timeUnderMouse = mouseX / oldScale - Offset;
            Scale = newScale;
            Offset = mouseX / newScale - timeUnderMouse;
            DrawGuideLines();
            UpdatePlayheadPosition();
            e.Handled = true;
        }

        private bool dragging;
        private Point dragPos;

        private void Guide_OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            //not a right click
            if (e.RightButton == MouseButtonState.Released)
            {
                dragging = true;
                dragPos = e.GetPosition(Guide);
                Guide.CaptureMouse();
            }
        }

        private void Guide_OnPreviewMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (dragging)
            {
                dragging = false;
                if (Guide.IsMouseCaptured)
                {
                    Guide.ReleaseMouseCapture();
                }
            }
        }

        private void Guide_OnMouseLeave(object sender, MouseEventArgs e)
        {
            if (dragging && !Guide.IsMouseCaptured)
            {
                dragging = false;
            }
        }

        private void Guide_OnPreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (dragging && Scale > 0 && double.IsFinite(Scale))
            {
                Point newPos = e.GetPosition(Guide);
                double xDiff = newPos.X - dragPos.X;
                Offset += xDiff / Scale;
                dragPos = newPos;
                DrawGuideLines();
                UpdatePlayheadPosition();
            }
        }

        #endregion

        private void Timeline_OnSizeChanged(object sender, SizeChangedEventArgs e)
        {
            DrawGuideLines();
            UpdatePlayheadPosition();
        }

        private Line FindPlayheadLine() => FindName("PlayheadLine") as Line;

        private void UpdatePlayheadPosition()
        {
            if (_playheadTime is not float time || FindPlayheadLine() is not { } playheadLine)
            {
                return;
            }

            double x = (time + Offset) * Scale;
            if (double.IsFinite(x))
            {
                Canvas.SetLeft(playheadLine, x);
                playheadLine.Visibility = Visibility.Visible;
            }
        }

        public void SetPlayheadTime(float time)
        {
            if (!float.IsFinite(time))
            {
                return;
            }

            _playheadTime = time;
            UpdatePlayheadPosition();
        }

        public void ClearPlayhead()
        {
            _playheadTime = null;
            if (FindPlayheadLine() is { } playheadLine)
            {
                playheadLine.Visibility = Visibility.Collapsed;
            }
        }

        public override void PopOut()
        {
            if (CurrentLoadedExport != null)
            {
                var elhw = new ExportLoaderHostedWindow(new Timeline(), CurrentLoadedExport)
                {
                    Title = $"{CurrentLoadedExport.UIndex} {CurrentLoadedExport.InstancedFullPath} - {CurrentLoadedExport.FileRef.FilePath}"
                };
                elhw.Show();
            }
        }

        public override void Dispose()
        {
            UnloadExport();
        }
    }
}
