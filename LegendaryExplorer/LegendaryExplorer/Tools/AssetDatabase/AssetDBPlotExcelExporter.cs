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

            if (!AssetDBFileUpdater.IsSupportedGame(game))
            {
                throw new ArgumentException($"Unsupported game for plot export: {game}", nameof(game));
            }

            BasegamePlotDatabase basegameDb = PlotDatabases.GetBasegamePlotDatabaseForGame(game);
            ModPlotContainer modContainer = PlotDatabases.HasModPlotDatabase(game)
                ? PlotDatabases.GetModPlotContainerForGame(game)
                : null;
            IReadOnlyList<string> customCategories = PlotDatabases.GetPlotCategoryNames(game);

            List<PlotExportRow> boolRows = BuildRowsForType(
                game,
                PlotRecordType.Bool,
                plotUsages?.Bools,
                basegameDb?.Bools,
                modContainer,
                customCategories);

            List<PlotExportRow> intRows = BuildRowsForType(
                game,
                PlotRecordType.Int,
                plotUsages?.Ints,
                basegameDb?.Ints,
                modContainer,
                customCategories);

            List<PlotExportRow> floatRows = BuildRowsForType(
                game,
                PlotRecordType.Float,
                plotUsages?.Floats,
                basegameDb?.Floats,
                modContainer,
                customCategories);

            List<PlotExportRow> transitionRows = BuildRowsForType(
                game,
                PlotRecordType.Transition,
                plotUsages?.Transitions,
                basegameDb?.Transitions,
                modContainer,
                customCategories);

            List<PlotExportRow> conditionalRows = BuildRowsForType(
                game,
                PlotRecordType.Conditional,
                plotUsages?.Conditionals,
                basegameDb?.Conditionals,
                modContainer,
                customCategories);

            var allRows = new List<PlotExportRow>(
                boolRows.Count + intRows.Count + floatRows.Count + transitionRows.Count + conditionalRows.Count);
            allRows.AddRange(boolRows);
            allRows.AddRange(intRows);
            allRows.AddRange(floatRows);
            allRows.AddRange(transitionRows);
            allRows.AddRange(conditionalRows);

            List<PlotExportRow> favoriteRows = allRows.Where(r => r.IsFavorite).ToList();

            var rowsByCategory = new Dictionary<string, List<PlotExportRow>>(customCategories.Count, StringComparer.OrdinalIgnoreCase);
            foreach (string categoryName in customCategories)
            {
                rowsByCategory.TryAdd(categoryName, new List<PlotExportRow>());
            }
            foreach (PlotExportRow row in allRows)
            {
                if (row.Categories.Count == 0) continue;
                foreach (string cat in row.Categories)
                {
                    if (rowsByCategory.TryGetValue(cat, out List<PlotExportRow> bucket))
                    {
                        bucket.Add(row);
                    }
                }
            }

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
                List<PlotExportRow> catRows = rowsByCategory[categoryName];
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

        private static List<PlotExportRow> BuildRowsForType<TElement>(
            MEGame game,
            PlotRecordType recordType,
            List<PlotRecord> assetDbRecords,
            Dictionary<int, TElement> basegameMap,
            ModPlotContainer modContainer,
            IReadOnlyList<string> customCategories) where TElement : PlotElement
        {
            PlotElementType elementType = recordType.ToPlotElementType();

            IReadOnlyList<int> userLabelIds = recordType switch
            {
                PlotRecordType.Bool => PlotDatabases.GetUserBoolLabelIDs(game),
                PlotRecordType.Int => PlotDatabases.GetUserIntLabelIDs(game),
                PlotRecordType.Float => PlotDatabases.GetUserFloatLabelIDs(game),
                PlotRecordType.Transition => PlotDatabases.GetUserTransitionLabelIDs(game),
                PlotRecordType.Conditional => PlotDatabases.GetUserConditionalLabelIDs(game),
                _ => Array.Empty<int>()
            };

            var favoriteIds = new HashSet<int>(PlotDatabases.GetFavoritePlotIDs(elementType, game));
            var customAddedIds = new HashSet<int>(PlotDatabases.GetUserCustomPlotElementIDs(elementType, game));
            var userLabelIdSet = new HashSet<int>(userLabelIds);

            // Build inverted ID -> categories map once instead of locking and scanning all categories per row.
            var categoriesById = new Dictionary<int, List<string>>();
            foreach (string categoryName in customCategories)
            {
                IReadOnlyList<int> catIds = PlotDatabases.GetPlotCategoryIDs(categoryName, elementType, game);
                foreach (int id in catIds)
                {
                    if (id < 0) continue;
                    if (!categoriesById.TryGetValue(id, out List<string> list))
                    {
                        list = new List<string>();
                        categoriesById[id] = list;
                    }
                    list.Add(categoryName);
                }
            }

            // Build mod-plot path lookup once so we avoid linear scans across modContainer.Mods per row.
            var modPathById = new Dictionary<int, string>();
            if (modContainer?.Mods != null)
            {
                foreach (ModPlotDatabase mod in modContainer.Mods)
                {
                    IEnumerable<KeyValuePair<int, PlotElement>> modEntries = recordType switch
                    {
                        PlotRecordType.Bool => mod.Bools.Select(kv => new KeyValuePair<int, PlotElement>(kv.Key, kv.Value)),
                        PlotRecordType.Int => mod.Ints.Select(kv => new KeyValuePair<int, PlotElement>(kv.Key, kv.Value)),
                        PlotRecordType.Float => mod.Floats.Select(kv => new KeyValuePair<int, PlotElement>(kv.Key, kv.Value)),
                        PlotRecordType.Transition => mod.Transitions.Select(kv => new KeyValuePair<int, PlotElement>(kv.Key, kv.Value)),
                        PlotRecordType.Conditional => mod.Conditionals.Select(kv => new KeyValuePair<int, PlotElement>(kv.Key, kv.Value)),
                        _ => Enumerable.Empty<KeyValuePair<int, PlotElement>>()
                    };
                    foreach (var kv in modEntries)
                    {
                        if (kv.Key >= 0)
                        {
                            modPathById.TryAdd(kv.Key, kv.Value?.Path ?? string.Empty);
                        }
                    }
                }
            }

            var allIds = CollectIds(
                basegameMap?.Keys,
                modPathById.Keys,
                userLabelIdSet,
                favoriteIds,
                customAddedIds,
                categoriesById.Keys);

            var usageCountById = new Dictionary<int, int>();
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

            int[] sortedIds = allIds.ToArray();
            Array.Sort(sortedIds);

            var rows = new List<PlotExportRow>(sortedIds.Length);
            IReadOnlyList<string> emptyCategories = Array.Empty<string>();
            foreach (int id in sortedIds)
            {
                string bioWareName = string.Empty;
                if (basegameMap != null && basegameMap.TryGetValue(id, out TElement baseEl) && baseEl?.Path != null)
                {
                    bioWareName = baseEl.Path;
                }
                else if (modPathById.TryGetValue(id, out string modPath))
                {
                    bioWareName = modPath;
                }

                string userSemanticName = userLabelIdSet.Contains(id)
                    && PlotDatabases.TryGetUserPlotLabel(id, elementType, game, out string userLabel)
                    ? userLabel ?? string.Empty
                    : string.Empty;
                bool isFavorite = favoriteIds.Contains(id);
                IReadOnlyList<string> categories = categoriesById.TryGetValue(id, out List<string> cats) ? cats : emptyCategories;
                string categoriesText = categories.Count > 0 ? string.Join(", ", categories) : string.Empty;
                int usageCount = usageCountById.TryGetValue(id, out int count) ? count : 0;
                bool isCustomAdded = customAddedIds.Contains(id);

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
            string cleaned = SanitizeSheetNameBase(desiredName);
            if (cleaned.Length > 31)
            {
                cleaned = SanitizeSheetNameBase(cleaned[..31]);
            }

            if (string.Equals(cleaned, "History", StringComparison.OrdinalIgnoreCase))
            {
                cleaned = "History_";
            }

            string candidate = cleaned;
            int suffix = 2;
            while (!usedNames.Add(candidate))
            {
                string suffixText = $" ({suffix++})";
                int maxBaseLen = Math.Max(1, 31 - suffixText.Length);
                string basePart = cleaned.Length > maxBaseLen
                    ? cleaned[..maxBaseLen].TrimEnd().TrimEnd('\'').TrimEnd()
                    : cleaned;
                if (string.IsNullOrEmpty(basePart))
                {
                    basePart = "Category";
                }
                candidate = basePart + suffixText;
            }

            return candidate;
        }

        private static string SanitizeSheetNameBase(string raw)
        {
            if (string.IsNullOrEmpty(raw))
            {
                return "Category";
            }

            Span<char> buffer = raw.Length <= 128 ? stackalloc char[raw.Length] : new char[raw.Length];
            int len = 0;
            foreach (char ch in raw)
            {
                if (ch < 0x20 || ch == 0x7F)
                {
                    continue;
                }
                buffer[len++] = Array.IndexOf(InvalidSheetNameChars, ch) >= 0 ? '_' : ch;
            }

            ReadOnlySpan<char> span = buffer[..len];
            // Strip leading/trailing whitespace and apostrophes iteratively so exposed characters are also trimmed.
            while (!span.IsEmpty)
            {
                ReadOnlySpan<char> trimmed = span.Trim().Trim('\'');
                if (trimmed.Length == span.Length)
                {
                    break;
                }
                span = trimmed;
            }

            return span.IsEmpty ? "Category" : span.ToString();
        }
    }
}
