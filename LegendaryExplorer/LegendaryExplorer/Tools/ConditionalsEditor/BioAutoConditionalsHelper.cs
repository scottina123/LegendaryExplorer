using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.UnrealScript;
using LegendaryExplorerCore.UnrealScript.Compiling.Errors;

namespace LegendaryExplorer.Tools.ConditionalsEditor
{
    /// <summary>
    /// Helper for discovering, reading, creating, renaming, compiling, and deleting
    /// LE1/LE2 (and ME1/ME2) conditionals stored as <c>BioAutoConditionals</c> UnrealScript
    /// functions inside <c>PlotManager*.pcc</c> and DLC <c>Startup_*.pcc</c> packages.
    /// </summary>
    public static partial class BioAutoConditionalsHelper
    {
        public const string BioAutoConditionalsClassName = "BioAutoConditionals";
        public const string BioConditionalsBaseClassName = "BioConditionals";

        private static readonly Regex ConditionalFuncNameRegex = new(@"^F(\d+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex SimpleConditionalFunctionRegex = new(
            @"^\s*(?:public\s+|private\s+|protected\s+)?(?:final\s+|static\s+|simulated\s+)*function\s+bool\s+(?<funcName>F\d+)\s*\(\s*BioWorldInfo\s+(?<worldVar>[A-Za-z_]\w*)\s*,\s*int\s+(?<argVar>[A-Za-z_]\w*)\s*\)\s*\{\s*(?:local\s+BioGlobalVariableTable\s+(?<gvVar>[A-Za-z_]\w*)\s*;\s*\k<gvVar>\s*=\s*\k<worldVar>\s*\.\s*GetGlobalVariables\s*\(\s*\)\s*;\s*)?return\s+(?<expr>.+?)\s*;\s*\}\s*$",
            RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex FunctionHeaderNameRegex = new(
            @"(\bfunction\s+bool\s+)F\d+(\s*\()",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static bool IsPackageFilePath(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                return false;
            }

            string ext = Path.GetExtension(filePath);
            return ext.Equals(".pcc", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".u", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".upk", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsSupportedConditionalFilePath(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                return false;
            }

            return Path.GetExtension(filePath).Equals(".cnd", StringComparison.OrdinalIgnoreCase)
                || IsPackageFilePath(filePath);
        }

        /// <summary>
        /// Parses a conditional ID from a BioAutoConditionals function name (e.g. <c>F143</c> -> <c>143</c>).
        /// </summary>
        public static bool TryParseConditionalFunctionId(string functionName, out int conditionalId)
        {
            conditionalId = 0;
            if (string.IsNullOrWhiteSpace(functionName))
            {
                return false;
            }

            Match match = ConditionalFuncNameRegex.Match(functionName);
            return match.Success && int.TryParse(match.Groups[1].Value, out conditionalId) && conditionalId > 0;
        }

        /// <summary>
        /// Finds the <c>BioAutoConditionals</c> (or <c>BioConditionals</c> subclass) class export in a package.
        /// </summary>
        public static ExportEntry FindConditionalsClass(IMEPackage package)
        {
            if (package == null)
            {
                return null;
            }

            ExportEntry exact = package.Exports.FirstOrDefault(e =>
                !e.IsDefaultObject
                && e.IsClass
                && e.ObjectName.Name.Equals(BioAutoConditionalsClassName, StringComparison.OrdinalIgnoreCase));
            if (exact != null)
            {
                return exact;
            }

            return package.Exports.FirstOrDefault(e =>
                !e.IsDefaultObject
                && e.IsClass
                && e.SuperClassName.Equals(BioConditionalsBaseClassName, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Returns all <c>F&lt;id&gt;</c> conditional function exports under the given conditionals class.
        /// </summary>
        public static List<(int Id, ExportEntry Export)> GetConditionalFunctionExports(IMEPackage package, ExportEntry conditionalsClass)
        {
            var results = new List<(int Id, ExportEntry Export)>();
            if (package == null || conditionalsClass == null)
            {
                return results;
            }

            foreach (ExportEntry exp in package.Exports)
            {
                if (exp.IsDefaultObject
                    || exp.Parent != conditionalsClass
                    || !exp.ClassName.Equals("Function", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (TryParseConditionalFunctionId(exp.ObjectName.Name, out int id))
                {
                    results.Add((id, exp));
                }
            }

            results.Sort(static (a, b) => a.Id.CompareTo(b.Id));
            return results;
        }

        /// <summary>
        /// Parses a decompiled UnrealScript conditional function into its return expression and variable names
        /// if it follows the standard single-return BioAutoConditionals structure.
        /// </summary>
        public static bool TryExtractReturnExpression(
            string scriptText,
            out string returnExpression,
            out string worldVarName,
            out string gvVarName,
            out string argVarName)
        {
            returnExpression = null;
            worldVarName = "bioWorld";
            gvVarName = "gv";
            argVarName = "Argument";

            if (string.IsNullOrWhiteSpace(scriptText))
            {
                return false;
            }

            Match match = SimpleConditionalFunctionRegex.Match(scriptText);
            if (!match.Success)
            {
                return false;
            }

            returnExpression = match.Groups["expr"].Value.Trim();
            if (string.IsNullOrEmpty(returnExpression))
            {
                return false;
            }

            // Reject bodies that still contain semicolons inside the matched return expression (multi-statement bodies)
            if (returnExpression.Contains(';'))
            {
                return false;
            }

            worldVarName = match.Groups["worldVar"].Value;
            argVarName = match.Groups["argVar"].Value;
            gvVarName = match.Groups["gvVar"].Success ? match.Groups["gvVar"].Value : "gv";
            return true;
        }

        /// <summary>
        /// Builds canonical UnrealScript source for a <c>BioAutoConditionals.F&lt;id&gt;</c> function
        /// from a boolean return expression.
        /// </summary>
        public static string BuildConditionalFunctionScript(int conditionalId, string returnExpression)
        {
            string expr = string.IsNullOrWhiteSpace(returnExpression) ? "FALSE" : returnExpression.Trim();
            if (UsesGlobalVariableTable(expr))
            {
                return
                    $"public function bool F{conditionalId}(BioWorldInfo bioWorld, int Argument)\r\n" +
                    "{\r\n" +
                    "    local BioGlobalVariableTable gv;\r\n" +
                    "\r\n" +
                    "    gv = bioWorld.GetGlobalVariables();\r\n" +
                    $"    return {expr};\r\n" +
                    "}";
            }

            return
                $"public function bool F{conditionalId}(BioWorldInfo bioWorld, int Argument)\r\n" +
                "{\r\n" +
                $"    return {expr};\r\n" +
                "}";
        }

        /// <summary>
        /// Updates the function declaration name inside UnrealScript text to match <c>F&lt;newId&gt;</c>.
        /// </summary>
        public static string RewriteFunctionIdInScript(string scriptText, int newId)
        {
            if (string.IsNullOrWhiteSpace(scriptText))
            {
                return BuildConditionalFunctionScript(newId, "FALSE");
            }

            return FunctionHeaderNameRegex.Replace(scriptText, $"${{1}}F{newId}${{2}}", 1);
        }

        /// <summary>
        /// Returns true if the expression references the <c>gv</c> global variable table.
        /// </summary>
        public static bool UsesGlobalVariableTable(string expression)
        {
            if (string.IsNullOrWhiteSpace(expression))
            {
                return false;
            }

            return Regex.IsMatch(expression, @"\bgv\s*\.", RegexOptions.IgnoreCase);
        }

        /// <summary>
        /// Creates a new <c>Function</c> export under <paramref name="conditionalsClass"/>, updates the class
        /// children chain and <c>LocalFunctionMap</c>, and compiles <paramref name="scriptText"/> into it.
        /// If compilation fails, the newly created export is trashed and the class metadata is restored.
        /// </summary>
        public static (ExportEntry Export, MessageLog Log) CreateAndCompileConditionalFunction(
            IMEPackage package,
            ExportEntry conditionalsClass,
            FileLib fileLib,
            UnrealScriptOptionsPackage usop,
            int conditionalId,
            string scriptText)
        {
            ExportEntry newFunc = ExportCreator.CreateExport(package, $"F{conditionalId}", "Function", conditionalsClass, indexed: false);
            newFunc.ObjectFlags = UnrealFlags.EObjectFlags.Public
                | UnrealFlags.EObjectFlags.LoadForClient
                | UnrealFlags.EObjectFlags.LoadForServer
                | UnrealFlags.EObjectFlags.LoadForEdit;
            newFunc.WriteBinary(UFunction.Create());

            RefreshConditionalsClassMetadata(conditionalsClass);

            string targetScript = RewriteFunctionIdInScript(scriptText, conditionalId);
            (_, MessageLog log) = UnrealScriptCompiler.CompileFunction(newFunc, targetScript, fileLib, usop);
            if (log.HasErrors || log.HasLexErrors)
            {
                EntryPruner.TrashEntryAndDescendants(newFunc);
                RefreshConditionalsClassMetadata(conditionalsClass);
                return (null, log);
            }

            RefreshConditionalsClassMetadata(conditionalsClass);
            return (newFunc, log);
        }

        /// <summary>
        /// Renames a conditional function export to <c>F&lt;newId&gt;</c> and refreshes the owning class metadata.
        /// </summary>
        public static void RenameConditionalFunction(ExportEntry functionExport, ExportEntry conditionalsClass, int newId)
        {
            if (functionExport == null)
            {
                return;
            }

            functionExport.ObjectName = new NameReference($"F{newId}");
            RefreshConditionalsClassMetadata(conditionalsClass);
        }

        /// <summary>
        /// Deletes (trashes) a conditional function export and refreshes the owning class metadata.
        /// </summary>
        public static void DeleteConditionalFunction(ExportEntry functionExport, ExportEntry conditionalsClass)
        {
            if (functionExport == null)
            {
                return;
            }

            EntryPruner.TrashEntryAndDescendants(functionExport);
            RefreshConditionalsClassMetadata(conditionalsClass);
        }

        /// <summary>
        /// Rebuilds the <c>UStruct</c> children chain and <c>UClass.LocalFunctionMap</c> on <c>BioAutoConditionals</c>.
        /// </summary>
        public static void RefreshConditionalsClassMetadata(ExportEntry conditionalsClass)
        {
            if (conditionalsClass == null)
            {
                return;
            }

            var uClass = conditionalsClass.GetBinaryData<UClass>();
            uClass.UpdateChildrenChain(relinkChildrenStructs: false);
            uClass.UpdateLocalFunctions();
            conditionalsClass.WriteBinary(uClass);
        }

        /// <summary>
        /// Enumerates candidate conditional package files for LE1/LE2/ME1/ME2 in descending DLC mount priority
        /// followed by basegame <c>PlotManager*.pcc</c> files.
        /// Includes LE2 DLC <c>Startup_*_INT.pcc</c> packages where DLC conditionals reside.
        /// </summary>
        public static List<string> EnumerateConditionalPackagesForGame(MEGame game, bool includeModDlc = true)
        {
            var results = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void AddIfCandidate(string path)
            {
                if (!string.IsNullOrWhiteSpace(path) && File.Exists(path) && seen.Add(path))
                {
                    results.Add(path);
                }
            }

            if (game is MEGame.LE1 or MEGame.LE2 or MEGame.ME2)
            {
                string cookedDirName = game.CookedDirName();
                string dlcRoot = MEDirectories.GetDLCPath(game);
                IEnumerable<string> dlcFolders;
                if (includeModDlc)
                {
                    dlcFolders = MELoadedDLC.GetEnabledDLCFolders(game)
                        .OrderByDescending(dir => MELoadedDLC.GetMountPriority(dir, game));
                }
                else
                {
                    dlcFolders = !string.IsNullOrWhiteSpace(dlcRoot) && Directory.Exists(dlcRoot)
                        ? MEDirectories.OfficialDLC(game)
                            .Select(name => Path.Combine(dlcRoot, name))
                            .Where(Directory.Exists)
                            .OrderByDescending(dir => MELoadedDLC.GetMountPriority(dir, game))
                        : Enumerable.Empty<string>();
                }

                foreach (string dlcDir in dlcFolders)
                {
                    string dlcCooked = Path.Combine(dlcDir, cookedDirName);
                    if (!Directory.Exists(dlcCooked))
                    {
                        continue;
                    }

                    // LE2 DLC conditionals live in Startup_*_INT.pcc (or PlotManager*.pcc)
                    foreach (string file in Directory.EnumerateFiles(dlcCooked, "*.pcc")
                        .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase))
                    {
                        string fileName = Path.GetFileName(file);
                        if (IsDlcConditionalCandidateFileName(fileName))
                        {
                            AddIfCandidate(file);
                        }
                    }
                }

                string baseCooked = MEDirectories.GetCookedPath(game);
                if (!string.IsNullOrWhiteSpace(baseCooked) && Directory.Exists(baseCooked))
                {
                    // Check DLC plot manager files in basegame cooked dir (e.g. LE1 PlotManagerDLC_UNC.pcc) before PlotManager.pcc
                    foreach (string file in Directory.EnumerateFiles(baseCooked, "PlotManager*.pcc")
                        .OrderByDescending(f => !Path.GetFileName(f).Equals("PlotManager.pcc", StringComparison.OrdinalIgnoreCase))
                        .ThenBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase))
                    {
                        string fileName = Path.GetFileName(file);
                        if (fileName.StartsWith("PlotManagerMap", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }
                        AddIfCandidate(file);
                    }
                }
            }
            else if (game == MEGame.ME1)
            {
                string dlcRoot = MEDirectories.GetDLCPath(game);
                IEnumerable<string> dlcFolders = includeModDlc
                    ? MELoadedDLC.GetEnabledDLCFolders(game)
                    : !string.IsNullOrWhiteSpace(dlcRoot) && Directory.Exists(dlcRoot)
                        ? MEDirectories.OfficialDLC(game).Select(name => Path.Combine(dlcRoot, name)).Where(Directory.Exists)
                        : Enumerable.Empty<string>();

                foreach (string dlcDir in dlcFolders)
                {
                    foreach (string file in Directory.EnumerateFiles(dlcDir, "PlotManager*.upk", SearchOption.AllDirectories)
                        .Concat(Directory.EnumerateFiles(dlcDir, "PlotManager*.u", SearchOption.AllDirectories)))
                    {
                        if (!Path.GetFileName(file).StartsWith("PlotManagerMap", StringComparison.OrdinalIgnoreCase))
                        {
                            AddIfCandidate(file);
                        }
                    }
                }

                string baseCooked = MEDirectories.GetCookedPath(game);
                if (!string.IsNullOrWhiteSpace(baseCooked) && Directory.Exists(baseCooked))
                {
                    foreach (string file in Directory.EnumerateFiles(baseCooked, "PlotManager*.upk", SearchOption.AllDirectories)
                        .Concat(Directory.EnumerateFiles(baseCooked, "PlotManager*.u", SearchOption.AllDirectories)))
                    {
                        if (!Path.GetFileName(file).StartsWith("PlotManagerMap", StringComparison.OrdinalIgnoreCase))
                        {
                            AddIfCandidate(file);
                        }
                    }
                }
            }

            return results;
        }

        private static bool IsDlcConditionalCandidateFileName(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName) || !fileName.EndsWith(".pcc", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (fileName.StartsWith("PlotManagerMap", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (fileName.StartsWith("PlotManager", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (fileName.StartsWith("Startup", StringComparison.OrdinalIgnoreCase))
            {
                // Include INT startup files and unlocalized Startup_*.pcc; exclude non-INT localized duplicates
                if (fileName.EndsWith("_INT.pcc", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                string stem = Path.GetFileNameWithoutExtension(fileName);
                int lastUnderscore = stem.LastIndexOf('_');
                if (lastUnderscore >= 0)
                {
                    string suffix = stem[(lastUnderscore + 1)..];
                    if (suffix.Equals("DEU", StringComparison.OrdinalIgnoreCase)
                        || suffix.Equals("ESN", StringComparison.OrdinalIgnoreCase)
                        || suffix.Equals("FRA", StringComparison.OrdinalIgnoreCase)
                        || suffix.Equals("ITA", StringComparison.OrdinalIgnoreCase)
                        || suffix.Equals("JPN", StringComparison.OrdinalIgnoreCase)
                        || suffix.Equals("POL", StringComparison.OrdinalIgnoreCase)
                        || suffix.Equals("RUS", StringComparison.OrdinalIgnoreCase)
                        || suffix.Equals("DE", StringComparison.OrdinalIgnoreCase)
                        || suffix.Equals("ES", StringComparison.OrdinalIgnoreCase)
                        || suffix.Equals("FE", StringComparison.OrdinalIgnoreCase)
                        || suffix.Equals("FR", StringComparison.OrdinalIgnoreCase)
                        || suffix.Equals("GE", StringComparison.OrdinalIgnoreCase)
                        || suffix.Equals("IE", StringComparison.OrdinalIgnoreCase)
                        || suffix.Equals("IT", StringComparison.OrdinalIgnoreCase)
                        || suffix.Equals("JA", StringComparison.OrdinalIgnoreCase)
                        || suffix.Equals("PL", StringComparison.OrdinalIgnoreCase)
                        || suffix.Equals("PLPC", StringComparison.OrdinalIgnoreCase)
                        || suffix.Equals("RA", StringComparison.OrdinalIgnoreCase)
                        || suffix.Equals("RU", StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }
                }

                return true;
            }

            return false;
        }

        /// <summary>
        /// Quickly scans a package file (header/export table only) to check whether it contains a
        /// <c>BioAutoConditionals</c> class, and optionally whether it defines <c>F&lt;conditionalId&gt;</c>.
        /// </summary>
        public static bool PackageContainsConditionals(string filePath, int? conditionalId = null)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                return false;
            }

            try
            {
                using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 65536, FileOptions.SequentialScan);
                using IMEPackage pcc = MEPackageHandler.UnsafeLazyLoadForScan(fs, filePath);

                if (pcc.findName(BioAutoConditionalsClassName) < 0 && pcc.findName(BioConditionalsBaseClassName) < 0)
                {
                    return false;
                }

                ExportEntry condClass = FindConditionalsClass(pcc);
                if (condClass == null)
                {
                    return false;
                }

                if (!conditionalId.HasValue)
                {
                    return true;
                }

                string targetName = $"F{conditionalId.Value}";
                if (pcc.findName(targetName) < 0)
                {
                    return false;
                }

                return pcc.Exports.Any(e =>
                    !e.IsDefaultObject
                    && e.Parent == condClass
                    && e.ClassName.Equals("Function", StringComparison.OrdinalIgnoreCase)
                    && e.ObjectName.Name.Equals(targetName, StringComparison.OrdinalIgnoreCase));
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Locates the highest-priority mounted conditional file (<c>.cnd</c> for Game3, or
        /// <c>PlotManager*.pcc</c> / DLC <c>Startup_*_INT.pcc</c> for Game1/Game2) defining <paramref name="conditionalId"/>.
        /// </summary>
        public static string FindConditionalFileContainingId(MEGame game, int conditionalId)
        {
            if (conditionalId <= 0)
            {
                return null;
            }

            if (game.IsGame3())
            {
                var cookedDirs = MELoadedDLC.GetEnabledDLCFolders(game)
                    .OrderByDescending(dir => MELoadedDLC.GetMountPriority(dir, game))
                    .Select(dir => Path.Combine(dir, game.CookedDirName()))
                    .Append(MEDirectories.GetCookedPath(game))
                    .Where(dir => !string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir));

                foreach (string cndFile in cookedDirs.SelectMany(dir => Directory.EnumerateFiles(dir, "*.cnd")))
                {
                    try
                    {
                        var cnd = CNDFile.FromFile(cndFile);
                        if (cnd.ConditionalEntries.Any(c => c.ID == conditionalId))
                        {
                            return cndFile;
                        }
                    }
                    catch
                    {
                        // Skip unreadable .cnd files
                    }
                }

                return null;
            }

            foreach (string packagePath in EnumerateConditionalPackagesForGame(game, includeModDlc: true))
            {
                if (PackageContainsConditionals(packagePath, conditionalId))
                {
                    return packagePath;
                }
            }

            return null;
        }
    }
}
