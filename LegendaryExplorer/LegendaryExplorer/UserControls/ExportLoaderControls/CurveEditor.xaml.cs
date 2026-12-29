using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using ClosedXML.Excel;
using LegendaryExplorer.Dialogs;
using LegendaryExplorer.Misc;
using LegendaryExplorer.Tools.PackageEditor.Experiments;
using LegendaryExplorer.UserControls.SharedToolControls;
using LegendaryExplorer.UserControls.SharedToolControls.Curves;
using LegendaryExplorerCore.Gammtek.Extensions;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using Microsoft.WindowsAPICodePack.Dialogs;
using MessageBox = LegendaryExplorer.SharedUI.ThemedMessageBox;

namespace LegendaryExplorer.UserControls.ExportLoaderControls
{
    /// <summary>
    /// Interaction logic for CurveEditor.xaml
    /// </summary>
    public sealed partial class CurveEditor : ExportLoaderControl
    {
        public List<CurveEdInterpCurve> InterpCurveTracks;
        private bool isCommitting;

        public float Time
        {
            get
            {
                float time = 0;
                if (InterpCurveTracks != null)
                {
                    foreach (Curve curve in InterpCurveTracks.SelectMany(interpCurve => interpCurve.Curves))
                    {
                        if (curve.CurvePoints.Last?.Value.InVal is float inVal && inVal > time)
                        {
                            time = inVal;
                        }
                    }
                }

                return time;
            }
        }

        public CurveEditor() : base("Curve Editor")
        {
            InitializeComponent();
        }

        // A curve that isn't an export's property (LoadCurve): its game, what it's called, and what's given each change to it
        private MEGame curvesGame;
        private string curvesName;
        private Action<StructProperty> commitCurve;

        private MEGame Game => CurrentLoadedExport?.Game ?? curvesGame;
        //what files of its curves are called
        private string FileStem => CurrentLoadedExport is { } export ? $"{export.ObjectNameString}_{export.UIndex}" : curvesName;

        /// <summary>
        /// Edits a curve that isn't an export's property: <paramref name="curve"/>, an InterpCurve struct of <paramref name="game"/>,
        /// called <paramref name="name"/>. <paramref name="commit"/> is called after each change.
        /// </summary>
        /// <param name="channelNames">What to call its curves (defaults to X, Y and Z)</param>
        public void LoadCurve(MEGame game, string name, StructProperty curve, Action<StructProperty> commit, IReadOnlyList<string> channelNames = null)
        {
            if (CurrentLoadedExport != null) UnloadExport();
            graph.Clear();
            curvesGame = game;
            curvesName = name;
            commitCurve = null;
            InterpCurveTracks = [new CurveEdInterpCurve(game, curve, channelNames)];
            foreach (var channel in InterpCurveTracks.SelectMany(track => track.Curves)) channel.SaveChanges = Commit;
            TrackList.ItemsSource = InterpCurveTracks;
            CurrentExportName_TextBlock.Text = name;
            btnClamped.Visibility = game is MEGame.ME1 or MEGame.ME2 ? Visibility.Collapsed : Visibility.Visible;
            UpdateShiftTrackMoveButtonVisibility();
            commitCurve = commit;
            if (InterpCurveTracks.SelectMany(track => track.Curves).FirstOrDefault() is { } first) first.IsSelected = true;
            graph.Paint(true);
        }

        public override void PopOut()
        {
            if (CurrentLoadedExport != null)
            {
                var elhw = new ExportLoaderHostedWindow(new CurveEditor(), CurrentLoadedExport)
                {
                    Title = $"{CurrentLoadedExport.UIndex} {CurrentLoadedExport.InstancedFullPath} - {CurrentLoadedExport.FileRef.FilePath}"
                };
                elhw.Show();
            }
        }

        public override void LoadExport(ExportEntry exportEntry)
        {
            if (CurrentLoadedExport != exportEntry || !IsKeyboardFocusWithin)
            {
                commitCurve = null;
                graph.Clear();
                CurrentLoadedExport = exportEntry;
                Load();
                string fullPath = exportEntry.InstancedFullPath;
                int mainSeqIdx = fullPath.IndexOf("Main_Sequence.");
                if (mainSeqIdx >= 0)
                {
                    fullPath = fullPath.Substring("Main_Sequence.".Length + mainSeqIdx);
                }
                CurrentExportName_TextBlock.Text = fullPath;
                btnClamped.Visibility = CurrentLoadedExport.Game switch
                {
                    MEGame.ME1 => Visibility.Collapsed,
                    MEGame.ME2 => Visibility.Collapsed,
                    _ => Visibility.Visible
                };
                UpdateShiftTrackMoveButtonVisibility();

            }
        }

        public CurveEditor(ExportEntry exp) : base("Curve Editor")
        {
            InitializeComponent();
            LoadExport(exp);
        }

        private void Load()
        {
            InterpCurveTracks = new List<CurveEdInterpCurve>();

            var props = CurrentLoadedExport.GetProperties();
            foreach (var prop in props)
            {
                if (prop is StructProperty structProp)
                {
                    if (Enum.TryParse(structProp.StructType, out CurveType _))
                    {
                        InterpCurveTracks.Add(new CurveEdInterpCurve(CurrentLoadedExport.FileRef, structProp));
                    }
                }
            }

            foreach (var interpCurve in InterpCurveTracks)
            {
                foreach (var curve in interpCurve.Curves)
                {
                    curve.SaveChanges = Commit;
                }
            }

            TrackList.ItemsSource = InterpCurveTracks;
            graph.Paint();
        }

        private void TrackList_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            CurveGraph.TrackLoading = true;
            if (e.NewValue is Curve curve)
            {
                graph.SelectedCurve = curve;
            }
            graph.Paint(true);
            CurveGraph.TrackLoading = false;
        }

        private void graph_SelectedPointChanged(object sender, RoutedPropertyChangedEventArgs<CurvePoint> e)
        {
            if (e.NewValue == null)
            {
                return;
            }
            switch (e.NewValue.InterpMode)
            {
                case EInterpCurveMode.CIM_Linear:
                    btnLinear.IsChecked = true;
                    break;
                case EInterpCurveMode.CIM_CurveAuto:
                    btnAuto.IsChecked = true;
                    break;
                case EInterpCurveMode.CIM_Constant:
                    btnConstant.IsChecked = true;
                    break;
                case EInterpCurveMode.CIM_CurveUser:
                    btnUser.IsChecked = true;
                    break;
                case EInterpCurveMode.CIM_CurveBreak:
                    btnBreak.IsChecked = true;
                    break;
                case EInterpCurveMode.CIM_CurveAutoClamped:
                    btnClamped.IsChecked = true;
                    break;
            }
        }

        private void btnInterpMode_Click(object sender, RoutedEventArgs e)
        {
            CurvePoint selectedPoint = graph.SelectedPoint;
            if (selectedPoint != null)
            {
                selectedPoint.InterpMode = (sender as RadioButton)?.Name switch
                {
                    nameof(btnLinear) => EInterpCurveMode.CIM_Linear,
                    nameof(btnAuto) => EInterpCurveMode.CIM_CurveAuto,
                    nameof(btnConstant) => EInterpCurveMode.CIM_Constant,
                    nameof(btnUser) => EInterpCurveMode.CIM_CurveUser,
                    nameof(btnBreak) => EInterpCurveMode.CIM_CurveBreak,
                    nameof(btnClamped) when Game is not (MEGame.ME1 or MEGame.ME2) => EInterpCurveMode.CIM_CurveAutoClamped,
                    _ => selectedPoint.InterpMode
                };
                graph.Paint();
                graph.SelectedPoint = selectedPoint;
            }
        }

        private void Commit()
        {
            if (isCommitting || CurveGraph.TrackLoading || CurrentLoadedExport is null && commitCurve is null)
            {
                return;
            }

            isCommitting = true;
            try
            {
                if (commitCurve is not null && InterpCurveTracks is [var track])
                {
                    commitCurve(track.WriteProperties());
                }
                else if (CurrentLoadedExport is not null)
                {
                    var props = CurrentLoadedExport.GetProperties();
                    foreach (CurveEdInterpCurve item in InterpCurveTracks)
                    {
                        props.AddOrReplaceProp(item.WriteProperties());
                    }
                    CurrentLoadedExport.WriteProperties(props);
                }
            }
            finally
            {
                isCommitting = false;
            }
        }

        public void ExportCurvesToXLS()
        {
            if (InterpCurveTracks is null || InterpCurveTracks.Count == 0)
            {
                return;
            }

            using var workbook = new XLWorkbook();
            var worksheet = workbook.Worksheets.Add("Curve");
            var trackKeys = new SortedDictionary<float, List<float?>>();  // time is key, then all the floats at that time
            var curveList = new List<string>();  //List of column names
            //write data to list
            int columnIndex = 0;
            foreach (var track in InterpCurveTracks)
            {
                foreach (var curve in track.Curves)
                {
                    columnIndex++;
                    curveList.Add(curve.Name);
                    foreach (var point in curve.CurvePoints)
                    {
                        float time = point.InVal;
                        if (!trackKeys.TryGetValue(time, out var rowValues))
                        {
                            rowValues = new List<float?>();
                            trackKeys.Add(time, rowValues);
                        }
                        while (rowValues.Count < columnIndex - 1)
                        {
                            rowValues.Add(null);
                        }
                        rowValues.Add(point.OutVal);
                    }
                }
            }

            //Write to XL
            int xlrow = 1;
            int xlcol = 1;
            worksheet.Cell(xlrow, xlcol).Value = "Time";
            foreach (var cn in curveList)
            {
                xlcol++;
                worksheet.Cell(xlrow, xlcol).Value = cn;
            }

            foreach (var tk in trackKeys)
            {
                xlrow++;
                xlcol = 1;
                worksheet.Cell(xlrow, xlcol).Value = tk.Key.ToString();
                foreach (var point in tk.Value)
                {
                    xlcol++;
                    if (point.HasValue)
                        worksheet.Cell(xlrow, xlcol).Value = point.Value.ToString();
                }
            }

            var m = new CommonSaveFileDialog
            {
                Title = "Select excel output",
                DefaultFileName = $"{FileStem}.xlsx",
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
                    MessageBox.Show($"Curves exported to {System.IO.Path.GetFileName(m.FileName)}.");
                }
                catch
                {
                    MessageBox.Show($"Save to {System.IO.Path.GetFileName(m.FileName)} failed.\nCheck the excel file is not open.");
                }
            }
        }

        public void ImportCurvesFromXLS()
        {
            if (InterpCurveTracks is null || InterpCurveTracks.Count == 0)
            {
                return;
            }

            var wdlg = MessageBox.Show("Do you want to import a new curve from Excel and overwrite the existing curve values?\n \nThe sheet must be in the correct format:\n- Headers must match the overwritten curves\n- All cells must contain a value\n- Time values must be ordered.\n- Values only, no links or formulas", "Import Curves", MessageBoxButton.OKCancel);
            if (wdlg == MessageBoxResult.Cancel)
                return;

            var curveList = new List<string>(); //List of headers
            foreach (var otrack in InterpCurveTracks)
            {
                foreach (var ocurve in otrack.Curves)
                {
                    curveList.Add(ocurve.Name);
                }
            }

            var oDlg = new OpenFileDialog //Load Excel
            {
                Filter = "Excel Files (*.xlsx)|*.xlsx",
                Title = "Import Excel table",
                CustomPlaces = AppDirectories.GameCustomPlaces
            };

            if (DirectoryMemory.ShowDialog(oDlg) != true)
                return;

            using var Workbook = new XLWorkbook(oDlg.FileName);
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
                for (int hdr = 0; hdr < curveList.Count; hdr++) //skip time (first) column
                {
                    var expected = curveList[hdr];
                    var returned = iWorksheet.Cell(1, hdr + 2).GetString(); //+2 as XL starts at 1, and skip time column
                    if (expected != returned)
                    {
                        MessageBox.Show("The imported column headers do not match.\nPlease check import sheet.  Aborting.", "Import Curves", MessageBoxButton.OK);
                        return;
                    }
                }
                //Check time is in order
                float previoustime = float.NegativeInfinity;
                for (int row = 2; row <= xlrowCount; row++)
                {
                    var t = iWorksheet.Cell(row, 1).Value.ToString();
                    if (!float.TryParse(t, out float time) || !float.IsFinite(time) || time < previoustime)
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

                //Import data to curves
                foreach (var track in InterpCurveTracks)
                {
                    foreach (var curve in track.Curves)
                    {
                        string cname = curve.Name;
                        int xlcolumn = curveList.IndexOf(cname) + 2;  //Find correct column offset as XL starts at 1, skip first column (time)
                        var points = new List<CurvePoint>();

                        for (int xlrow = 2; xlrow <= xlrowCount; xlrow++) //Get Excel points start at 2 because top contains headers
                        {
                            var time = iWorksheet.Cell(xlrow, 1).Value.ToString();
                            var outval = iWorksheet.Cell(xlrow, xlcolumn).Value.ToString();
                            if (outval != null && float.TryParse(time, out float t) && float.TryParse(outval, out float v))
                            {
                                points.Add(new CurvePoint(t, v, 0, 0, EInterpCurveMode.CIM_CurveUser));
                            }
                            else
                            {
                                MessageBox.Show("Data error. Aborted");
                                return;
                            }
                        }
                        ReplacePoints(curve, points);
                    }
                    Commit();
                }
                graph.Paint(true);
                MessageBox.Show("Import complete.", "Import Curves");
            }
#if DEBUG
            catch (Exception e)
#else
            catch (Exception)
#endif
            {
                MessageBox.Show("Import failed. Check Import data.\n", "Error");
#if DEBUG
                MessageBox.Show($"{e.FlattenException()}", "Error");
#endif
            }
        }

        /// <summary>
        /// Has <paramref name="curve"/>'s points be <paramref name="points"/>, added as the curve adds a point so that editing one saves the curve. Nothing's
        /// saved for the replacement itself: the importer commits once its curves are all replaced
        /// </summary>
        internal static void ReplacePoints(Curve curve, IEnumerable<CurvePoint> points)
        {
            curve.CurvePoints.Clear();
            foreach (var point in points) curve.AddPoint(point, curve.CurvePoints.Last, before: false, notify: false);
        }

        public override void UnloadExport()
        {
            //(fork: every change is committed as it's made, so nothing is left to commit here)
            commitCurve = null;

            graph.Clear();
            InterpCurveTracks = null;
            CurrentLoadedExport = null;
            CurrentExportName_TextBlock.Text = null;
            UpdateShiftTrackMoveButtonVisibility();
        }

        public override bool CanParse(ExportEntry exportEntry)
        {
            if (exportEntry is null)
            {
                return false;
            }

            var props = exportEntry.GetProperties();
            foreach (var prop in props)
            {
                if (prop is StructProperty structProp
                    && Enum.TryParse(structProp.StructType, out CurveType _))
                {
                    return true;
                }
            }
            return false;
        }

        public override void Dispose()
        {
            UnloadExport();
            if (TrackList.ItemsSource is List<CurveEdInterpCurve> curvelist)
            {
                foreach (var interpCurve in curvelist)
                {
                    foreach (var curve in interpCurve.Curves)
                    {
                        curve.SaveChanges = null;
                    }
                }
            }
            graph.Clear();
            graph.Dispose();
        }

        private void UpdateShiftTrackMoveButtonVisibility()
        {
            bool canShift = PackageEditorExperimentsM.CanShiftInterpTrackMove(CurrentLoadedExport);
            Visibility visibility = canShift ? Visibility.Visible : Visibility.Collapsed;
            ShiftTrackMove_Button.Visibility = visibility;
            ShiftAllTrackMoves_Button.Visibility = visibility;

            if (canShift)
            {
                bool hasOwningInterpData = PackageEditorExperimentsM.FindOwningInterpData(CurrentLoadedExport) is not null;
                ShiftAllTrackMoves_Button.ToolTip = hasOwningInterpData
                    ? "Shift all InterpTrackMoves in this InterpData"
                    : "Shift all InterpTrackMoves in this package";
            }
        }

        private void ShiftTrackMove_Click(object sender, RoutedEventArgs e)
        {
            if (!PackageEditorExperimentsM.CanShiftInterpTrackMove(CurrentLoadedExport))
            {
                return;
            }

            var dialog = new ShiftInterpTrackDialog(includeTimeOffset: true, includeAnchorObjectMoves: false, "Shift Selected InterpTrackMove")
            {
                Owner = Window.GetWindow(this)
            };
            if (dialog.ShowDialog() != true)
            {
                return;
            }

            ShiftCurrentTrackMove(dialog.Parameters);
        }

        internal bool ShiftCurrentTrackMove(ShiftInterpTrackParameters parameters)
        {
            if (parameters is null || !PackageEditorExperimentsM.CanShiftInterpTrackMove(CurrentLoadedExport))
            {
                return false;
            }

            PackageEditorExperimentsM.ShiftInterpTrackMove(CurrentLoadedExport, parameters);
            ReloadLoadedExportPreservingSelection();
            return true;
        }

        private void ShiftAllTrackMoves_Click(object sender, RoutedEventArgs e)
        {
            if (!PackageEditorExperimentsM.CanShiftInterpTrackMove(CurrentLoadedExport))
            {
                return;
            }

            var dialog = new ShiftInterpTrackDialog(includeTimeOffset: true, includeAnchorObjectMoves: true, "Shift All InterpTrackMoves")
            {
                Owner = Window.GetWindow(this)
            };
            if (dialog.ShowDialog() != true)
            {
                return;
            }

            ShiftAllTrackMoves(dialog.Parameters);
        }

        internal int ShiftAllTrackMoves(ShiftInterpTrackParameters parameters)
        {
            if (parameters is null || !PackageEditorExperimentsM.CanShiftInterpTrackMove(CurrentLoadedExport))
            {
                return 0;
            }

            ExportEntry interpData = PackageEditorExperimentsM.FindOwningInterpData(CurrentLoadedExport);
            IReadOnlyList<ExportEntry> targets = interpData is not null
                ? PackageEditorExperimentsM.GetInterpTrackMovesForInterpData(interpData)
                : CurrentLoadedExport.FileRef.Exports.Where(PackageEditorExperimentsM.CanShiftInterpTrackMove).ToList();

            List<ExportEntry> shiftedTracks = PackageEditorExperimentsM.ShiftInterpTrackMoves(targets, parameters);
            if (shiftedTracks.Any(track => track.UIndex == CurrentLoadedExport.UIndex))
            {
                ReloadLoadedExportPreservingSelection();
            }

            return shiftedTracks.Count;
        }

        private void ReloadLoadedExportPreservingSelection()
        {
            if (CurrentLoadedExport is null)
            {
                return;
            }

            string selectedTrackName = null;
            string selectedCurveName = graph.SelectedCurve?.Name;
            if (InterpCurveTracks != null && graph.SelectedCurve != null)
            {
                selectedTrackName = InterpCurveTracks
                    .FirstOrDefault(track => track.Curves.Contains(graph.SelectedCurve))?.Name;
            }

            graph.Clear();
            Load();

            Curve curveToSelect = null;
            if (selectedTrackName != null && selectedCurveName != null)
            {
                curveToSelect = InterpCurveTracks
                    .FirstOrDefault(track => track.Name == selectedTrackName)?
                    .Curves.FirstOrDefault(curve => curve.Name == selectedCurveName);
            }
            curveToSelect ??= InterpCurveTracks.SelectMany(track => track.Curves).FirstOrDefault();

            if (curveToSelect != null)
            {
                curveToSelect.IsSelected = true;
                graph.SelectedCurve = curveToSelect;
            }
            graph.Paint(true);
        }

        private void ImportFromExcel_Click(object sender, RoutedEventArgs e)
        {
            ImportCurvesFromXLS();
        }

        private void ExportToExcel_Click(object sender, RoutedEventArgs e)
        {
            ExportCurvesToXLS();
        }

        private void ExportSingleCurveToExcel_Click(object sender, RoutedEventArgs e)
        {
            var curve = graph.SelectedCurve;
            if (curve is null)
            {
                return;
            }

            using var workbook = new XLWorkbook();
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
                DefaultFileName = $"{FileStem}_{curve.Name}.xlsx",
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

        private void SetReferenceCurve(object sender, RoutedEventArgs e)
        {
            graph.ComparisonCurve = graph.SelectedCurve;
            graph.Paint();
        }
    }
}
