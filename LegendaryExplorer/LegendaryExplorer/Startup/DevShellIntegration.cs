using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Shell;
using LegendaryExplorer.Libraries;
using LegendaryExplorer.MainWindow.Development;
using LegendaryExplorer.Misc.AppSettings;
using Microsoft.Win32;

namespace LegendaryExplorer.Startup;

/// <summary>
/// Registers the "Rebuild LEX and Launch" action in the Windows taskbar Jump List (also used by Start menu pins)
/// and in the Windows Explorer context menu for this fork's executable and shortcuts pointing to it.
/// </summary>
internal static class DevShellIntegration
{
    public const string RebuildAndLaunchTitle = "Rebuild LEX and Launch";
    public const string RebuildAndLaunchDescription = "Builds Legendary Explorer from source and launches the new build";
    internal const string ShellVerbName = "LegendaryExplorer.Fork.RebuildAndLaunch";

    private const string DefaultClassesSubKeyPath = @"Software\Classes";
    private const int SHCNE_ASSOCCHANGED = 0x8000000;
    private const int SHCNF_FLUSH = 0x1000;

    /// <summary>
    /// Runs shell integration refresh without blocking the UI thread on repository/registry I/O.
    /// </summary>
    internal static void RefreshAsync(Application app = null)
    {
        Application targetApp = app ?? Application.Current;
        string executablePath = Environment.ProcessPath;
        string configuredRepoPath = Settings.Development_RepositoryPath;
        string baseDirectory = AppContext.BaseDirectory;
        string iconPath = TaskbarIdentity.GetTaskbarIconPath();

        System.Threading.Tasks.Task.Run(() =>
        {
            string repositoryRoot = LexBuilder.ResolveRepositoryRoot(configuredRepoPath, baseDirectory);
            bool enabled = !string.IsNullOrEmpty(repositoryRoot)
                           && !string.IsNullOrEmpty(executablePath)
                           && File.Exists(executablePath);

            if (targetApp != null)
            {
                targetApp.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () =>
                {
                    try
                    {
                        JumpList jumpList = CreateJumpList(enabled, executablePath, iconPath);
                        JumpList.SetJumpList(targetApp, jumpList);
                    }
                    catch (Exception ex)
                    {
                        Trace.WriteLine($"Could not update LEX taskbar Jump List: {ex.Message}");
                    }
                });
            }

            try
            {
                IReadOnlyList<string> candidatePaths = enabled
                    ? LexBuilder.GetCandidateExecutablePaths(executablePath, repositoryRoot)
                    : Array.Empty<string>();
                bool changed = UpdateExplorerContextMenus(enabled, executablePath, iconPath, candidatePaths, Registry.CurrentUser, DefaultClassesSubKeyPath);
                if (changed)
                {
                    WindowsAPI.SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_FLUSH, IntPtr.Zero, IntPtr.Zero);
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Could not update LEX Explorer context menu: {ex.Message}");
            }
        });
    }

    /// <summary>
    /// Synchronizes the taskbar Jump List and Explorer context menus with whether a LEX source repository is available.
    /// </summary>
    internal static void Refresh(Application app = null)
    {
        string executablePath = Environment.ProcessPath;
        string repositoryRoot = LexBuilder.ResolveRepositoryRoot(Settings.Development_RepositoryPath, AppContext.BaseDirectory);
        string iconPath = TaskbarIdentity.GetTaskbarIconPath();
        bool enabled = !string.IsNullOrEmpty(repositoryRoot)
                       && !string.IsNullOrEmpty(executablePath)
                       && File.Exists(executablePath);

        Application targetApp = app ?? Application.Current;
        if (targetApp != null)
        {
            try
            {
                JumpList jumpList = CreateJumpList(enabled, executablePath, iconPath);
                JumpList.SetJumpList(targetApp, jumpList);
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Could not update LEX taskbar Jump List: {ex.Message}");
            }
        }

        try
        {
            IReadOnlyList<string> candidatePaths = enabled
                ? LexBuilder.GetCandidateExecutablePaths(executablePath, repositoryRoot)
                : Array.Empty<string>();
            bool changed = UpdateExplorerContextMenus(enabled, executablePath, iconPath, candidatePaths, Registry.CurrentUser, DefaultClassesSubKeyPath);
            if (changed)
            {
                WindowsAPI.SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_FLUSH, IntPtr.Zero, IntPtr.Zero);
            }
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Could not update LEX Explorer context menu: {ex.Message}");
        }
    }

    internal static JumpList CreateJumpList(bool enabled, string executablePath, string iconPath)
    {
        var jumpList = new JumpList();
        if (enabled && !string.IsNullOrWhiteSpace(executablePath))
        {
            string effectiveIcon = !string.IsNullOrWhiteSpace(iconPath) ? iconPath : executablePath;
            jumpList.JumpItems.Add(new JumpTask
            {
                Title = RebuildAndLaunchTitle,
                Description = RebuildAndLaunchDescription,
                ApplicationPath = executablePath,
                Arguments = CommandLineArgs.RebuildAndLaunchOption,
                WorkingDirectory = Path.GetDirectoryName(executablePath) ?? AppContext.BaseDirectory,
                IconResourcePath = effectiveIcon,
                IconResourceIndex = 0
            });
        }
        return jumpList;
    }

    internal static string FormatIconLocation(string iconPath) =>
        string.IsNullOrWhiteSpace(iconPath) ? null : $"\"{iconPath}\",0";

    internal static string BuildAppliesToExpression(string propertyName, IReadOnlyList<string> executablePaths)
    {
        if (string.IsNullOrWhiteSpace(propertyName) || executablePaths == null || executablePaths.Count == 0)
        {
            return null;
        }

        var clauses = executablePaths
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(p => $"{propertyName}:=\"{p.Replace("\"", "")}\"")
            .ToList();

        return clauses.Count == 0 ? null : string.Join(" OR ", clauses);
    }

    internal static bool UpdateExplorerContextMenus(
        bool enabled,
        string executablePath,
        string iconPath,
        IReadOnlyList<string> candidateExecutablePaths,
        RegistryKey rootKey,
        string classesSubKeyPath = DefaultClassesSubKeyPath)
    {
        string exeVerbPath = $@"{classesSubKeyPath}\exefile\shell\{ShellVerbName}";
        string lnkVerbPath = $@"{classesSubKeyPath}\lnkfile\shell\{ShellVerbName}";

        bool changed = false;
        if (!enabled || string.IsNullOrWhiteSpace(executablePath) || candidateExecutablePaths == null || candidateExecutablePaths.Count == 0)
        {
            changed |= DeleteSubKeyTreeIfPresent(rootKey, exeVerbPath);
            changed |= DeleteSubKeyTreeIfPresent(rootKey, lnkVerbPath);
            return changed;
        }

        string iconValue = FormatIconLocation(!string.IsNullOrWhiteSpace(iconPath) ? iconPath : executablePath);
        string exeAppliesTo = BuildAppliesToExpression("System.ParsingPath", candidateExecutablePaths);
        string lnkAppliesTo = BuildAppliesToExpression("System.Link.TargetParsingPath", candidateExecutablePaths);

        changed |= SetShellVerb(rootKey, exeVerbPath, RebuildAndLaunchTitle, iconValue, exeAppliesTo,
            $"\"%1\" {CommandLineArgs.RebuildAndLaunchOption}");
        changed |= SetShellVerb(rootKey, lnkVerbPath, RebuildAndLaunchTitle, iconValue, lnkAppliesTo,
            $"\"{executablePath}\" {CommandLineArgs.RebuildAndLaunchOption}");

        return changed;
    }

    private static bool SetShellVerb(RegistryKey rootKey, string verbKeyPath, string displayName, string iconValue, string appliesTo, string command)
    {
        bool changed = false;
        using (var verbKey = rootKey.CreateSubKey(verbKeyPath))
        {
            if (verbKey == null) return false;
            changed |= SetStringValue(verbKey, null, displayName);
            changed |= SetStringValue(verbKey, "MUIVerb", displayName);
            if (!string.IsNullOrWhiteSpace(iconValue))
            {
                changed |= SetStringValue(verbKey, "Icon", iconValue);
            }
            if (!string.IsNullOrWhiteSpace(appliesTo))
            {
                changed |= SetStringValue(verbKey, "AppliesTo", appliesTo);
            }
        }

        using (var commandKey = rootKey.CreateSubKey($@"{verbKeyPath}\command"))
        {
            if (commandKey != null)
            {
                changed |= SetStringValue(commandKey, null, command);
            }
        }

        return changed;
    }

    private static bool SetStringValue(RegistryKey key, string name, string value)
    {
        if (string.Equals(key.GetValue(name) as string, value, StringComparison.Ordinal))
        {
            return false;
        }
        key.SetValue(name, value, RegistryValueKind.String);
        return true;
    }

    private static bool DeleteSubKeyTreeIfPresent(RegistryKey rootKey, string subKeyPath)
    {
        using var existing = rootKey.OpenSubKey(subKeyPath);
        if (existing == null) return false;
        rootKey.DeleteSubKeyTree(subKeyPath, throwOnMissingSubKey: false);
        return true;
    }
}
