using System;
using LegendaryExplorer.Misc;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.PlotDatabase;
using LegendaryExplorerCore.PlotDatabase.Databases;

namespace LegendaryExplorer.Tools.ConditionalsEditor
{
    internal readonly record struct ConditionalLabelInfo(string UserLabel, string FallbackPath)
    {
        public bool HasUserLabel => !string.IsNullOrWhiteSpace(UserLabel);
        public string DisplayPath => HasUserLabel ? UserLabel : FallbackPath;
    }

    /// <summary>
    /// Reads and writes user-chosen semantic conditional names stored in <see cref="PlotDatabases"/>
    /// with BioWare and Mod Plot Database names as fallback.
    /// </summary>
    internal static class ConditionalLabelStore
    {
        private static bool _initializedFromAppData;

        public static void EnsureLoaded(string appDataFolder = null)
        {
            string folder = appDataFolder ?? AppDirectories.AppDataFolder;
            if (!_initializedFromAppData && !string.IsNullOrWhiteSpace(folder))
            {
                PlotDatabases.LoadUserConditionalLabels(folder);
                _initializedFromAppData = true;
            }
        }

        public static ConditionalLabelInfo GetLabelInfo(int conditionalId, MEGame game = MEGame.LE3)
        {
            EnsureLoaded();
            if (game is MEGame.LE1 or MEGame.LE2 or MEGame.LE3 or MEGame.ME1 or MEGame.ME2 or MEGame.ME3)
            {
                var modContainer = PlotDatabases.GetModPlotContainerForGame(game);
                if (modContainer.Mods.IsEmpty() && !string.IsNullOrWhiteSpace(AppDirectories.AppDataFolder))
                {
                    modContainer.LoadModsFromDisk(AppDirectories.AppDataFolder);
                }
            }

            PlotDatabases.TryGetUserConditionalLabel(conditionalId, game, out string userLabel);
            string fallbackPath = PlotDatabases.FindPlotConditionalByID(conditionalId, game)?.Path;
            return new ConditionalLabelInfo(userLabel, fallbackPath);
        }

        public static ConditionalLabelInfo SetUserLabel(
            int conditionalId,
            string newLabel,
            MEGame game = MEGame.LE3,
            string appDataFolder = null)
        {
            string folder = appDataFolder ?? AppDirectories.AppDataFolder;
            if (appDataFolder == null)
            {
                EnsureLoaded(folder);
            }

            PlotDatabases.SetUserConditionalLabel(conditionalId, game, newLabel, folder);
            PlotDatabases.TryGetUserConditionalLabel(conditionalId, game, out string savedLabel);
            string fallbackPath = PlotDatabases.FindPlotConditionalByID(conditionalId, game)?.Path;
            return new ConditionalLabelInfo(savedLabel, fallbackPath);
        }
    }
}
