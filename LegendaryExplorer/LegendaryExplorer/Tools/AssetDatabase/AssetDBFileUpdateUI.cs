using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using LegendaryExplorer.Misc;
using LegendaryExplorer.SharedUI;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Packages;

namespace LegendaryExplorer.Tools.AssetDatabase
{
    /// <summary>
    /// Shared WPF workflow for invoking <see cref="AssetDBFileUpdater"/> from package-editing windows,
    /// handling unsaved-change prompts, busy indicator updates, and live Asset Database refresh.
    /// </summary>
    public static class AssetDBFileUpdateUI
    {
        public static async Task<string> UpdateForPackageAsync(
            Window owner,
            IMEPackage pcc,
            Action<string> setBusy,
            Action endBusy,
            Action<string> updateBusyText)
        {
            if (pcc == null)
            {
                return null;
            }

            if (!AssetDBFileUpdater.IsSupportedGame(pcc.Game))
            {
                string unsupportedMsg = $"Asset Database updates are not supported for {pcc.Game} files.";
                ThemedMessageBox.Show(owner, unsupportedMsg, "Update Asset Database", MessageBoxButton.OK, MessageBoxImage.Warning);
                return unsupportedMsg;
            }

            if (pcc.IsModified)
            {
                string displayName = Path.GetFileName(pcc.FilePath) ?? "This package";
                MessageBoxResult saveChoice = ThemedMessageBox.Show(
                    owner,
                    $"{displayName} has unsaved changes. Save before updating the Asset Database?",
                    "Update Asset Database",
                    MessageBoxButton.YesNoCancel,
                    MessageBoxImage.Question);

                if (saveChoice == MessageBoxResult.Cancel)
                {
                    return null;
                }

                if (saveChoice == MessageBoxResult.Yes)
                {
                    if (!await pcc.SaveWithMountWarningAsync(owner))
                    {
                        return null;
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(pcc.FilePath) || !File.Exists(pcc.FilePath))
            {
                const string notOnDiskMsg = "Save the package file to disk before updating the Asset Database.";
                ThemedMessageBox.Show(owner, notOnDiskMsg, "Update Asset Database", MessageBoxButton.OK, MessageBoxImage.Warning);
                return notOnDiskMsg;
            }

            return await UpdateFilesWithBusyAsync(owner, pcc.Game, [pcc.FilePath], setBusy, endBusy, updateBusyText);
        }

        public static async Task<string> UpdateForPackagesAsync(
            Window owner,
            MEGame game,
            IReadOnlyList<IMEPackage> packages,
            Action<string> setBusy,
            Action endBusy,
            Action<string> updateBusyText,
            Func<Task<bool>> customSaveAction = null,
            bool hasExtraDirtyState = false)
        {
            if (packages == null || packages.Count == 0)
            {
                return null;
            }

            if (!AssetDBFileUpdater.IsSupportedGame(game))
            {
                string unsupportedMsg = $"Asset Database updates are not supported for {game} files.";
                ThemedMessageBox.Show(owner, unsupportedMsg, "Update Asset Database", MessageBoxButton.OK, MessageBoxImage.Warning);
                return unsupportedMsg;
            }

            List<IMEPackage> modifiedPackages = packages.Where(p => p is { IsModified: true }).Distinct().ToList();
            if (hasExtraDirtyState || modifiedPackages.Count > 0)
            {
                string prompt = modifiedPackages.Count == 1 && !hasExtraDirtyState
                    ? $"{Path.GetFileName(modifiedPackages[0].FilePath) ?? "This package"} has unsaved changes. Save before updating the Asset Database?"
                    : "One or more open packages have unsaved changes. Save before updating the Asset Database?";

                MessageBoxResult saveChoice = ThemedMessageBox.Show(
                    owner,
                    prompt,
                    "Update Asset Database",
                    MessageBoxButton.YesNoCancel,
                    MessageBoxImage.Question);

                if (saveChoice == MessageBoxResult.Cancel)
                {
                    return null;
                }

                if (saveChoice == MessageBoxResult.Yes)
                {
                    if (customSaveAction != null)
                    {
                        if (!await customSaveAction())
                        {
                            return null;
                        }
                    }
                    else
                    {
                        foreach (IMEPackage modified in modifiedPackages)
                        {
                            if (!await modified.SaveWithMountWarningAsync(owner))
                            {
                                return null;
                            }
                        }
                    }
                }
            }

            List<string> filePaths = packages
                .Where(p => p != null && !string.IsNullOrWhiteSpace(p.FilePath) && File.Exists(p.FilePath))
                .Select(p => p.FilePath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (filePaths.Count == 0)
            {
                const string notOnDiskMsg = "Save the package file(s) to disk before updating the Asset Database.";
                ThemedMessageBox.Show(owner, notOnDiskMsg, "Update Asset Database", MessageBoxButton.OK, MessageBoxImage.Warning);
                return notOnDiskMsg;
            }

            return await UpdateFilesWithBusyAsync(owner, game, filePaths, setBusy, endBusy, updateBusyText);
        }

        public static async Task<string> UpdateFilesWithBusyAsync(
            Window owner,
            MEGame game,
            IEnumerable<string> filePaths,
            Action<string> setBusy,
            Action endBusy,
            Action<string> updateBusyText)
        {
            setBusy?.Invoke($"Updating {game} Asset Database...");
            CommandManager.InvalidateRequerySuggested();

            bool isDone = false;
            var dispatcher = owner?.Dispatcher ?? Application.Current?.Dispatcher;
            void PostBusyText(string status)
            {
                if (updateBusyText == null) return;
                if (dispatcher == null)
                {
                    if (!isDone) updateBusyText(status);
                    return;
                }
                dispatcher.BeginInvoke(() =>
                {
                    if (!isDone)
                    {
                        updateBusyText(status);
                    }
                });
            }

            try
            {
                AssetDBFileUpdateResult result = await AssetDBFileUpdater.UpdateFilesAsync(
                    game,
                    filePaths,
                    PostBusyText);

                if (!result.Success)
                {
                    ThemedMessageBox.Show(owner, result.ErrorMessage, "Update Asset Database", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return result.ErrorMessage;
                }

                AssetDatabaseWindow.RefreshOpenWindows(game, result.UpdatedDatabase);
                updateBusyText?.Invoke("Updating plot references...");
                await Task.Run(() => PlotReferencesStore.UpdateFromDatabase(game, result.UpdatedDatabase));
                return AssetDBFileUpdater.FormatSummary(result);
            }
            catch (Exception ex)
            {
                ThemedMessageBox.Show(
                    owner,
                    $"Failed to update {game} Asset Database:\n\n{ex.FlattenException()}",
                    "Update Asset Database",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                return $"Failed to update {game} Asset Database.";
            }
            finally
            {
                isDone = true;
                endBusy?.Invoke();
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }
}
