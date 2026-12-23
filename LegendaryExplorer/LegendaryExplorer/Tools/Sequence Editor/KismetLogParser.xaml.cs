using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using LegendaryExplorer.Misc;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using Microsoft.AppCenter.Analytics;
using Path = System.IO.Path;
using MessageBox = LegendaryExplorer.SharedUI.ThemedMessageBox;

namespace LegendaryExplorer.Tools.Sequence_Editor
{
    /// <summary>
    /// Interaction logic for KismetLogParser.xaml
    /// </summary>
    public partial class KismetLogParser : NotifyPropertyChangedControlBase
    {
        static string KismetLogME3Path => ME3Directory.DefaultGamePath != null ? Path.Combine(ME3Directory.DefaultGamePath, "Binaries", "Win32", "KismetLog.txt") : "";
        static string KismetLogME2Path => ME2Directory.DefaultGamePath != null ? Path.Combine(ME2Directory.DefaultGamePath, "Binaries", "KismetLog.txt") : "";
        static string KismetLogME1Path => ME1Directory.DefaultGamePath != null ? Path.Combine(ME1Directory.DefaultGamePath, "Binaries", "KismetLog.txt") : ""; // Does not exist
        static string KismetLogLE1Path => LE1Directory.DefaultGamePath != null ? Path.Combine(LE1Directory.DefaultGamePath, "Binaries", "Win64", "Logs", "KismetLogger.log") : "";
        static string KismetLogLE2Path => LE2Directory.DefaultGamePath != null ? Path.Combine(LE2Directory.DefaultGamePath, "Binaries", "Win64", "Logs", "KismetLogger.log") : "";
        static string KismetLogLE3Path => LE3Directory.DefaultGamePath != null ? Path.Combine(LE3Directory.DefaultGamePath, "Binaries", "Win64", "Logs", "KismetLogger.log") : "";

        public static string KismetLogPath(MEGame game) => game switch
        {
            MEGame.ME1 => KismetLogME1Path,
            MEGame.ME2 => KismetLogME2Path,
            MEGame.ME3 => KismetLogME3Path,
            MEGame.LE1 => KismetLogLE1Path,
            MEGame.LE2 => KismetLogLE2Path,
            MEGame.LE3 => KismetLogLE3Path,
            _ => null
        };

        public Action<string, int> ExportFound { get; set; }
        public ObservableCollectionExtended<LoggerInfo> LogLines { get; } = new();
        public string FilterPccFileName { get; set; }

        private WeakReference<IMEPackage> activePackageRef;
        private MEGame Game;

        public KismetLogParser()
        {
            InitializeComponent();
            DataContext = this;
        }

        public void LoadLog(MEGame game, IMEPackage pcc = null, ExportEntry filterToSequence = null)
        {
            Analytics.TrackEvent("Used feature", new Dictionary<string, string>() { { "Feature name", "Kismet Logger for " + game } });
            activePackageRef = pcc != null ? new WeakReference<IMEPackage>(pcc) : null;
            string filterPccFileName = string.IsNullOrEmpty(pcc?.FilePath) ? null : Path.GetFileNameWithoutExtension(pcc.FilePath);
            FilterPccFileName = filterPccFileName;
            Game = game;
            LogLines.ClearEx();

            string logPath = KismetLogPath(Game);
            if (string.IsNullOrEmpty(logPath) || !File.Exists(logPath))
            {
                return;
            }

            HashSet<string> allowedPaths = null;
            if (pcc != null && filterToSequence != null)
            {
                allowedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                int seqUIndex = filterToSequence.UIndex;
                foreach (ExportEntry exp in pcc.Exports)
                {
                    if (exp.idxLink == seqUIndex)
                    {
                        allowedPaths.Add(exp.InstancedFullPath);
                    }
                }
            }

            try
            {
                var parsedLines = new List<LoggerInfo>();
                using var fs = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(fs);
                int lineIndex = 0;
                while (reader.ReadLine() is { } line)
                {
                    if (lineIndex++ < 4)
                    {
                        continue;
                    }

                    if (ParseLoggerLine(line, pcc != null, filterPccFileName, allowedPaths) is { } info)
                    {
                        parsedLines.Add(info);
                    }
                }
                LogLines.AddRange(parsedLines);
            }
            catch (IOException ex)
            {
                MessageBox.Show(Window.GetWindow(this), $"Could not read Kismet log file:\n{ex.Message}", "Error reading log", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// Parses a line from Kismet Logger output
        /// </summary>
        private static LoggerInfo ParseLoggerLine(string line, bool filterByPackage, string filterPccFileName, HashSet<string> allowedPaths)
        {
            string[] args = line.Split(' ', 4, StringSplitOptions.RemoveEmptyEntries);
            if (args.Length >= 3)
            {
                // Time / Object Class / Instanced Full Path
                int dotIdx = args[2].IndexOf('.');
                if (dotIdx <= 0 || dotIdx >= args[2].Length - 1) return null;
                string packageName = args[2].Substring(0, dotIdx);
                string fullInstancedPath = args[2].Substring(dotIdx + 1);
                if (!filterByPackage || string.Equals(filterPccFileName, packageName, StringComparison.OrdinalIgnoreCase))
                {
                    // Filter to sequence (if active) before allocating LoggerInfo
                    if (allowedPaths != null && !allowedPaths.Contains(fullInstancedPath))
                    {
                        return null;
                    }

                    var newInfo = new LoggerInfo
                    {
                        fullLine = line,
                        activationTime = args[0].Trim('[', ']'),
                        packageName = packageName,
                        className = args[1],
                        fullInstancedPath = fullInstancedPath,
                        inputPin = args.Length >= 4 ? args[3].Trim() : null
                    };

                    return newInfo;
                }
            }

            return null;
        }

        public class LoggerInfo
        {
            public string fullLine { get; set; }

            /// <summary>
            /// The package this object is contained in
            /// </summary>
            public string packageName { get; set; }
            /// <summary>
            /// The class name of the object
            /// </summary>
            public string className { get; set; }
            /// <summary>
            /// The instanced full path of the object
            /// </summary>
            public string fullInstancedPath { get; set; }
            /// <summary>
            /// What pin activated this object, if any
            /// </summary>
            public string inputPin { get; set; }
            /// <summary>
            /// The text that denotes how long into the game the activation took place after
            /// </summary>
            public string activationTime { get; set; }
        }

        private void ListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (e.AddedItems.Count == 1 && e.AddedItems[0] is LoggerInfo info)
            {
                // Prefer the currently loaded in-memory package if its name matches (handles mod workspaces & unsaved edits without double-opening)
                if (activePackageRef != null && activePackageRef.TryGetTarget(out IMEPackage openPcc)
                    && !string.IsNullOrEmpty(openPcc.FilePath)
                    && string.Equals(Path.GetFileNameWithoutExtension(openPcc.FilePath), info.packageName, StringComparison.OrdinalIgnoreCase))
                {
                    var openExport = openPcc.FindExport(info.fullInstancedPath);
                    if (openExport != null && openExport.ClassName == info.className)
                    {
                        ExportFound?.Invoke(openPcc.FilePath, openExport.UIndex);
                        return;
                    }
                }

                var filesLoadedInGame = MELoadedFiles.GetFilesLoadedInGame(Game);
                string filePath = null;
                string packageWithExtension = Path.ChangeExtension(info.packageName, "pcc");
                if (filesLoadedInGame.TryGetValue(packageWithExtension, out string directPath))
                {
                    filePath = directPath;
                }
                else
                {
                    var fileName = filesLoadedInGame.Keys.FirstOrDefault(t =>
                        Path.GetFileNameWithoutExtension(t)
                            .Equals(info.packageName, StringComparison.OrdinalIgnoreCase));
                    if (fileName is not null) filePath = filesLoadedInGame[fileName];
                }

                if (filePath != null)
                {
                    using var package = MEPackageHandler.OpenMEPackage(filePath);
                    var export = package.FindExport(info.fullInstancedPath);
                    if (export != null && export.ClassName == info.className)
                    {
                        ExportFound?.Invoke(filePath, export.UIndex);
                        return;
                    }
                }
                MessageBox.Show(Window.GetWindow(this), "Could not find matching export!");
            }
        }
    }
}
