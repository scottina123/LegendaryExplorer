using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ClosedXML.Excel;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.PlotDatabase;
using LegendaryExplorerCore.PlotDatabase.Databases;
using LegendaryExplorerCore.PlotDatabase.PlotElements;

namespace LegendaryExplorer.Tools.AssetDatabase
{
    public sealed class AssetDBPlotExcelExportResult
    {
        public int TotalRows { get; init; }
        public int BoolCount { get; init; }
        public int IntCount { get; init; }
        public int FloatCount { get; init; }
        public int TransitionCount { get; init; }
        public int ConditionalCount { get; init; }
        public int FavoriteCount { get; init; }
        public int CustomCategorySheetCount { get; init; }
    }

    /// <summary>
    /// Exports all plot elements (Bools, Ints, Floats, Transitions, Conditionals), Favorites,
    /// and user-defined custom categories to a multi-sheet Excel (.xlsx) workbook with separate
    /// BioWare / Plot DB Name and User Semantic Name columns.
    /// </summary>
    public static class AssetDBPlotExcelExporter
    {
        private sealed record PlotExportRow(
            PlotRecordType Type,
            int Id,
            string BioWareName,
            string UserSemanticName,
            bool IsFavorite,
            IReadOnlyList<string> Categories,
            string CategoriesText,
            int UsageCount,
            bool IsCustomAdded);

        private static readonly char[] InvalidSheetNameChars = [':', '\\', '/', '?', '*', '[', ']'];

        public static AssetDBPlotExcelExportResult ExportToExcel(string outputPath, MEGame game, PlotUsageDB plotUsages = null)
        {
            if (string.IsNullOrWhiteSpace(outputPath))
            {
                throw new ArgumentException("Output file path is required.", nameof(outputPath));
            }

            if (game is MEGame.Unknown or MEGame.UDK)
            {
                throw new ArgumentException($"Unsupported game for plot export: {game}", nameof(game));
            }

            BasegamePlotDatabase basegameDb = PlotDatabases.GetBasegamePlotDatabaseForGame(game);
            ModPlotContainer modContainer = game.IsLEGame() ? PlotDatabases.GetModPlotContainerForGame(game) : null;
            IReadOnlyList<string> customCategories = PlotDatabases.GetPlotCategoryNames(game);

            List<PlotExportRow> boolRows = BuildRowsForType(
                game,
                PlotRecordType.Bool,
                plotUsages?.Bools,
                CollectIds(
                    basegameDb?.Bools.Keys,
                    modContainer?.Mods.SelectMany(m => m.Bools.Keys),
                    PlotDatabases.GetUserBoolLabelIDs(game),
                    PlotDatabases.GetFavoritePlotIDs(PlotElementType.State, game),
                    PlotDatabases.GetUserCustomPlotElementIDs(PlotElementType.State, game),
                    PlotDatabases.GetAllCategorizedPlotIDs(PlotElementType.State, game)));

            List<PlotExportRow> intRows = BuildRowsForType(
                game,
                PlotRecordType.Int,
                plotUsages?.Ints,
                CollectIds(
                    basegameDb?.Ints.Keys,
                    modContainer?.Mods.SelectMany(m => m.Ints.Keys),
                    PlotDatabases.GetUserIntLabelIDs(game),
                    PlotDatabases.GetFavoritePlotIDs(PlotElementType.Integer, game),
                    PlotDatabases.GetUserCustomPlotElementIDs(PlotElementType.Integer, game),
                    PlotDatabases.GetAllCategorizedPlotIDs(PlotElementType.Integer, game)));

            List<PlotExportRow> floatRows = BuildRowsForType(
                game,
                PlotRecordType.Float,
                plotUsages?.Floats,
                CollectIds(
                    basegameDb?.Floats.Keys,
                    modContainer?.Mods.SelectMany(m => m.Floats.Keys),
                    PlotDatabases.GetUserFloatLabelIDs(game),
                    PlotDatabases.GetFavoritePlotIDs(PlotElementType.Float, game),
                    PlotDatabases.GetUserCustomPlotElementIDs(PlotElementType.Float, game),
                    PlotDatabases.GetAllCategorizedPlotIDs(PlotElementType.Float, game)));

            List<PlotExportRow> transitionRows = BuildRowsForType(
                game,
                PlotRecordType.Transition,
                plotUsages?.Transitions,
                CollectIds(
                    basegameDb?.Transitions.Keys,
                    modContainer?.Mods.SelectMany(m => m.Transitions.Keys),
                    PlotDatabases.GetUserTransitionLabelIDs(game),
                    PlotDatabases.GetFavoritePlotIDs(PlotElementType.Transition, game),
                    PlotDatabases.GetUserCustomPlotElementIDs(PlotElementType.Transition, game),
                    PlotDatabases.GetAllCategorizedPlotIDs(PlotElementType.Transition, game)));

            List<PlotExportRow> conditionalRows = BuildRowsForType(
                game,
                PlotRecordType.Conditional,
                plotUsages?.Conditionals,
                CollectIds(
                    basegameDb?.Conditionals.Keys,
                    modContainer?.Mods.SelectMany(m => m.Conditionals.Keys),
                    PlotDatabases.GetUserConditionalLabelIDs(game),
                    PlotDatabases.GetFavoritePlotIDs(PlotElementType.Conditional, game),
                    PlotDatabases.GetUserCustomPlotElementIDs(PlotElementType.Conditional, game),
                    PlotDatabases.GetAllCategorizedPlotIDs(PlotElementType.Conditional, game)));

            var allRows = new List<PlotExportRow>(
                boolRows.Count + intRows.Count + floatRows.Count + transitionRows.Count + conditionalRows.Count);
            allRows.AddRange(boolRows);
            allRows.AddRange(intRows);
            allRows.AddRange(floatRows);
            allRows.AddRange(transitionRows);
            allRows.AddRange(conditionalRows);

            List<PlotExportRow> favoriteRows = allRows.Where(r => r.IsFavorite).ToList();

            using var workbook = new XLWorkbook();
            var usedSheetNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            WriteSheet(workbook, MakeUniqueSheetName("All Plot Elements", usedSheetNames), allRows, includeTypeColumn: true, includeFavoriteColumn: true);
            WriteSheet(workbook, MakeUniqueSheetName("Bools", usedSheetNames), boolRows, includeTypeColumn: false, includeFavoriteColumn: true);
            WriteSheet(workbook, MakeUniqueSheetName("Ints", usedSheetNames), intRows, includeTypeColumn: false, includeFavoriteColumn: true);
            WriteSheet(workbook, MakeUniqueSheetName("Floats", usedSheetNames), floatRows, includeTypeColumn: false, includeFavoriteColumn: true);
            WriteSheet(workbook, MakeUniqueSheetName("Transitions", usedSheetNames), transitionRows, includeTypeColumn: false, includeFavoriteColumn: true);
            WriteSheet(workbook, MakeUniqueSheetName("Conditionals", usedSheetNames), conditionalRows, includeTypeColumn: false, includeFavoriteColumn: true);
            WriteSheet(workbook, MakeUniqueSheetName("Favorites", usedSheetNames), favoriteRows, includeTypeColumn: true, includeFavoriteColumn: false);

            int categorySheets = 0;
            foreach (string categoryName in customCategories)
            {
                List<PlotExportRow> catRows = allRows
                    .Where(r => r.Categories.Any(c => string.Equals(c, categoryName, StringComparison.OrdinalIgnoreCase)))
                    .ToList();
                string sheetName = MakeUniqueSheetName(categoryName, usedSheetNames);
                WriteSheet(workbook, sheetName, catRows, includeTypeColumn: true, includeFavoriteColumn: true);
                categorySheets++;
            }

            string dir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            workbook.SaveAs(outputPath);

            return new AssetDBPlotExcelExportResult
            {
                TotalRows = allRows.Count,
                BoolCount = boolRows.Count,
                IntCount = intRows.Count,
                FloatCount = floatRows.Count,
                TransitionCount = transitionRows.Count,
                ConditionalCount = conditionalRows.Count,
                FavoriteCount = favoriteRows.Count,
                CustomCategorySheetCount = categorySheets
            };
        }

        private static HashSet<int> CollectIds(params IEnumerable<int>[] sources)
        {
            var ids = new HashSet<int>();
            foreach (IEnumerable<int> source in sources)
            {
                if (source == null)
                {
                    continue;
                }

                foreach (int id in source)
                {
                    if (id >= 0)
                    {
                        ids.Add(id);
                    }
                }
            }
            return ids;
        }

        private static List<PlotExportRow> BuildRowsForType(
            MEGame game,
            PlotRecordType recordType,
            List<PlotRecord> assetDbRecords,
            HashSet<int> knownIds)
        {
            var usageCountById = new Dictionary<int, int>();
            var allIds = new HashSet<int>(knownIds);

            if (assetDbRecords != null)
            {
                foreach (PlotRecord rec in assetDbRecords)
                {
                    if (rec.ElementID >= 0)
                    {
                        allIds.Add(rec.ElementID);
                        usageCountById[rec.ElementID] = rec.Usages?.Count ?? 0;
                    }
                }
            }

            PlotElementType elementType = recordType.ToPlotElementType();
            var rows = new List<PlotExportRow>(allIds.Count);
            foreach (int id in allIds.OrderBy(i => i))
            {
                string bioWareName = PlotDatabases.FindPlotElementFromID(id, elementType, game)?.Path ?? string.Empty;
                string userSemanticName = PlotDatabases.TryGetUserPlotLabel(id, elementType, game, out string userLabel)
                    ? userLabel ?? string.Empty
                    : string.Empty;
                bool isFavorite = PlotDatabases.IsPlotFavorite(id, elementType, game);
                IReadOnlyList<string> categories = PlotDatabases.GetCategoriesForPlot(id, elementType, game);
                string categoriesText = categories.Count > 0 ? string.Join(", ", categories) : string.Empty;
                int usageCount = usageCountById.TryGetValue(id, out int count) ? count : 0;
                bool isCustomAdded = PlotDatabases.IsUserCustomPlotElement(id, elementType, game);

                rows.Add(new PlotExportRow(
                    recordType,
                    id,
                    bioWareName,
                    userSemanticName,
                    isFavorite,
                    categories,
                    categoriesText,
                    usageCount,
                    isCustomAdded));
            }

            return rows;
        }

        private static void WriteSheet(
            XLWorkbook workbook,
            string sheetName,
            List<PlotExportRow> rows,
            bool includeTypeColumn,
            bool includeFavoriteColumn)
        {
            IXLWorksheet ws = workbook.Worksheets.Add(sheetName);
            var headers = new List<string>();
            var widths = new List<double>();

            if (includeTypeColumn)
            {
                headers.Add("Type");
                widths.Add(14);
            }

            headers.Add("ID");
            widths.Add(12);

            headers.Add("BioWare / Plot DB Name");
            widths.Add(48);

            headers.Add("User Semantic Name");
            widths.Add(38);

            if (includeFavoriteColumn)
            {
                headers.Add("Favorite");
                widths.Add(10);
            }

            headers.Add("Categories");
            widths.Add(28);

            headers.Add("Usages");
            widths.Add(10);

            headers.Add("Custom Added");
            widths.Add(14);

            for (int c = 0; c < headers.Count; c++)
            {
                IXLCell cell = ws.Cell(1, c + 1);
                cell.Value = headers[c];
                cell.Style.Font.Bold = true;
                cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#D9E1F2");
                ws.Column(c + 1).Width = widths[c];
            }

            int rowNum = 2;
            foreach (PlotExportRow row in rows)
            {
                int col = 1;
                if (includeTypeColumn)
                {
                    ws.Cell(rowNum, col++).Value = row.Type.ToString();
                }

                ws.Cell(rowNum, col++).Value = row.Id;
                ws.Cell(rowNum, col++).Value = row.BioWareName;
                ws.Cell(rowNum, col++).Value = row.UserSemanticName;

                if (includeFavoriteColumn)
                {
                    ws.Cell(rowNum, col++).Value = row.IsFavorite ? "Yes" : string.Empty;
                }

                ws.Cell(rowNum, col++).Value = row.CategoriesText;
                ws.Cell(rowNum, col++).Value = row.UsageCount;
                ws.Cell(rowNum, col++).Value = row.IsCustomAdded ? "Yes" : string.Empty;

                rowNum++;
            }

            ws.SheetView.FreezeRows(1);
            ws.Range(1, 1, Math.Max(1, rowNum - 1), headers.Count).SetAutoFilter();
        }

        internal static string MakeUniqueSheetName(string desiredName, HashSet<string> usedNames)
        {
            string cleaned = desiredName?.Trim() ?? string.Empty;
            foreach (char invalid in InvalidSheetNameChars)
            {
                cleaned = cleaned.Replace(invalid, '_');
            }
            cleaned = cleaned.Trim('\'');

            if (string.IsNullOrWhiteSpace(cleaned))
            {
                cleaned = "Category";
            }

            if (cleaned.Length > 31)
            {
                cleaned = cleaned[..31].TrimEnd();
            }

            string candidate = cleaned;
            int suffix = 2;
            while (!usedNames.Add(candidate))
            {
                string suffixText = $" ({suffix++})";
                int maxBaseLen = Math.Max(1, 31 - suffixText.Length);
                string basePart = cleaned.Length > maxBaseLen ? cleaned[..maxBaseLen].TrimEnd() : cleaned;
                candidate = basePart + suffixText;
            }

            return candidate;
        }
    }
}
