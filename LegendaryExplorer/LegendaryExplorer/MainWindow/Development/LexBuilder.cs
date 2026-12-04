using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace LegendaryExplorer.MainWindow.Development
{
    internal sealed record LexToolchain(string MSBuild, string Dotnet, string DotnetSdk, string TargetFramework, string Notes)
    {
        /// <summary>Visual Studio's MSBuild (with the C++ tools) builds the solution like Visual Studio does, native dependencies included.</summary>
        public bool UsesVisualStudioMSBuild => MSBuild != null;
        public string Description => UsesVisualStudioMSBuild ? $"Visual Studio MSBuild ({MSBuild})" : $"dotnet build (SDK {DotnetSdk})";
    }

    internal sealed record LexBuildPaths(string RepositoryRoot, string Solution, string Project, string Configuration, string TargetFramework)
    {
        public string ProjectDirectory => Path.GetDirectoryName(Project);
        /// <summary>The folder the LegendaryExplorer project builds into (its WinDebug/WinRelease OutputPath).</summary>
        public string OutputDirectory => Path.Combine(ProjectDirectory, "bin", "x64", Configuration == "Release" ? "WinRelease" : "WinDebug", TargetFramework) + Path.DirectorySeparatorChar;
        /// <summary>Passed as LexStagedOutputPath; the SDK appends the target framework.</summary>
        public string StagingOutputPath => Path.Combine(ProjectDirectory, "bin", "x64", "LexStaged", Configuration) + Path.DirectorySeparatorChar;
        public string StagingDirectory => Path.Combine(StagingOutputPath, TargetFramework) + Path.DirectorySeparatorChar;
        /// <summary>Written only after a staged build succeeds; the installer refuses to copy a staging folder without it.</summary>
        public string StagingCompleteMarker => Path.Combine(StagingDirectory, ".lex-staged-build-complete");
    }

    /// <summary>
    /// Builds LEX from source with the same solution, configurations and output folders Visual Studio uses.
    /// </summary>
    internal static class LexBuilder
    {
        public const string ProjectName = "LegendaryExplorer";
        private static readonly string[] OutputProcessNames = { "LegendaryExplorer", "LEX.SwarmBridge" };

        public static LexBuildPaths GetPaths(string repositoryRoot, string configuration, string targetFramework) =>
            new(repositoryRoot,
                Path.Combine(repositoryRoot, "LegendaryExplorer", "LegendaryExplorer.sln"),
                Path.Combine(repositoryRoot, "LegendaryExplorer", "LegendaryExplorer", "LegendaryExplorer.csproj"),
                configuration,
                targetFramework);

        /// <summary>Reads the TargetFramework of the LEX project, e.g. net10.0-windows.</summary>
        public static string ReadTargetFramework(string projectFile)
        {
            var m = Regex.Match(File.ReadAllText(projectFile), @"<TargetFramework>\s*([^<\s]+)\s*</TargetFramework>");
            if (!m.Success) throw new InvalidOperationException($"Could not find the TargetFramework in {projectFile}");
            return m.Groups[1].Value;
        }

        /// <summary>
        /// Finds the build tools: the .NET SDK the project's target framework needs, and Visual Studio's MSBuild with the C++ tools for the
        /// solution's native projects (TexConverter, LightmassNative). Without the latter, only the managed projects are built.
        /// </summary>
        public static async Task<LexToolchain> DetectToolchainAsync(string targetFramework)
        {
            var m = Regex.Match(targetFramework, @"^net(\d+)\.");
            int requiredMajor = m.Success ? int.Parse(m.Groups[1].Value) : 0;

            var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var dotnet = DevProcess.FindExecutable("dotnet.exe", Path.Combine(programFiles, "dotnet", "dotnet.exe"));
            if (dotnet == null)
            {
                throw new InvalidOperationException($"The .NET SDK was not found. Install the .NET {requiredMajor} SDK (x64) from https://dotnet.microsoft.com/download.");
            }

            var sdks = await DevProcess.RunAsync(dotnet, new[] { "--list-sdks" }, null).ConfigureAwait(false);
            var sdkVersions = sdks.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(l => l.Split(' ')[0]).ToList();
            var sdk = sdkVersions.LastOrDefault(v => int.TryParse(v.Split('.')[0], out var major) && major >= requiredMajor);
            if (sdk == null)
            {
                throw new InvalidOperationException($"{targetFramework} needs the .NET {requiredMajor} SDK, but only these are installed: " +
                    $"{(sdkVersions.Count == 0 ? "none" : string.Join(", ", sdkVersions))}. Install it from https://dotnet.microsoft.com/download.");
            }

            string msbuild = null;
            string notes = null;
            var vswhere = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft Visual Studio", "Installer", "vswhere.exe");
            if (File.Exists(vswhere))
            {
                var found = await DevProcess.RunAsync(vswhere, new[]
                {
                    "-latest", "-prerelease", "-products", "*",
                    "-requires", "Microsoft.Component.MSBuild", "Microsoft.VisualStudio.Component.VC.Tools.x86.x64",
                    "-find", @"MSBuild\**\Bin\amd64\MSBuild.exe"
                }, null).ConfigureAwait(false);
                msbuild = found.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault(File.Exists);
            }
            if (msbuild == null)
            {
                notes = "Visual Studio's MSBuild with the C++ tools was not found, so the native TexConverter and LightmassNative projects are not rebuilt; " +
                        "their existing binaries are used.";
            }

            return new LexToolchain(msbuild, dotnet, sdk, targetFramework, notes);
        }

        /// <summary>Processes running an executable from <paramref name="directory"/> (they hold its files open).</summary>
        public static List<Process> GetProcessesRunningFrom(string directory)
        {
            var running = new List<Process>();
            foreach (var name in OutputProcessNames)
            {
                foreach (var process in Process.GetProcessesByName(name))
                {
                    try
                    {
                        if (DevProcess.IsSameOrUnder(process.MainModule?.FileName, directory))
                        {
                            running.Add(process);
                            continue;
                        }
                    }
                    catch
                    {
                        // Exited, or not ours to inspect
                    }
                    process.Dispose();
                }
            }
            return running;
        }

        public static (string executable, List<string> arguments) GetBuildCommand(LexToolchain toolchain, LexBuildPaths paths, bool staged)
        {
            var args = new List<string>();
            string exe;
            if (toolchain.UsesVisualStudioMSBuild)
            {
                // Building the solution's LegendaryExplorer target builds what Visual Studio builds for it, including the native projects
                // the solution lists as its dependencies, with the solution's configuration mapping (Debug -> WinDebug for C++).
                exe = toolchain.MSBuild;
                args.Add(paths.Solution);
                args.Add($"-t:{ProjectName}");
            }
            else
            {
                exe = toolchain.Dotnet;
                args.Add("build");
                args.Add(paths.Project);
            }
            args.AddRange(new[]
            {
                "-restore",
                "-m",
                "-nologo",
                "-nodeReuse:false",
                "-v:minimal",
                "-clp:NoSummary;ForceNoAlign",
                $"-p:Configuration={paths.Configuration}",
                "-p:Platform=x64",
            });
            if (staged)
            {
                args.Add($"-p:LexStagedOutputPath={paths.StagingOutputPath}");
            }
            return (exe, args);
        }

        /// <summary>
        /// Build tools must not inherit MSBuild state from the environment LEX was started in (e.g. launched from Visual Studio).
        /// </summary>
        public static Dictionary<string, string> GetBuildEnvironment()
        {
            var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1",
                ["DOTNET_NOLOGO"] = "1",
            };
            foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables())
            {
                var key = (string)e.Key;
                if (key.StartsWith("MSBuild", StringComparison.OrdinalIgnoreCase) || key.Equals("MSBUILD_EXE_PATH", StringComparison.OrdinalIgnoreCase)
                    || key.Equals("VSAPPIDDIR", StringComparison.OrdinalIgnoreCase) || key.Equals("VisualStudioVersion", StringComparison.OrdinalIgnoreCase))
                {
                    env[key] = null;
                }
            }
            return env;
        }

        #region Staged install

        private static Process _pendingInstaller;

        /// <summary>A pending installer must not copy a staging folder that is being rebuilt.</summary>
        public static void CancelPendingInstall(LexBuildPaths paths)
        {
            try
            {
                if (_pendingInstaller is { HasExited: false })
                {
                    _pendingInstaller.Kill();
                    _pendingInstaller.WaitForExit(5000);
                }
            }
            catch
            {
                // Already gone
            }
            _pendingInstaller = null;
            if (File.Exists(paths.StagingCompleteMarker)) File.Delete(paths.StagingCompleteMarker);
        }

        public static bool HasPendingInstall => _pendingInstaller is { HasExited: false };

        public static void MarkStagingComplete(LexBuildPaths paths) =>
            File.WriteAllText(paths.StagingCompleteMarker, DateTime.Now.ToString("O"));

        /// <summary>
        /// Starts a hidden helper that waits for this LEX to exit, then copies the staged build over the normal output folder (and optionally starts
        /// the new LEX). The existing build is never touched while it runs, and an incomplete staging folder is never copied.
        /// </summary>
        public static void ScheduleStagedInstall(LexBuildPaths paths, bool relaunch, string logFile)
        {
            if (_pendingInstaller is { HasExited: false })
            {
                try { _pendingInstaller.Kill(); } catch { /* exited */ }
            }

            var scriptDir = Path.Combine(Path.GetTempPath(), "LegendaryExplorer");
            Directory.CreateDirectory(scriptDir);
            var script = Path.Combine(scriptDir, "InstallStagedBuild.ps1");
            File.WriteAllText(script, InstallerScript);

            var exe = Path.Combine(paths.OutputDirectory, "LegendaryExplorer.exe");
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = scriptDir,
            };
            foreach (var arg in new[]
                     {
                         "-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script,
                         "-WaitPid", Environment.ProcessId.ToString(),
                         "-Source", Path.TrimEndingDirectorySeparator(paths.StagingDirectory),
                         "-Destination", Path.TrimEndingDirectorySeparator(paths.OutputDirectory),
                         "-Marker", paths.StagingCompleteMarker,
                         "-Log", logFile,
                     })
            {
                psi.ArgumentList.Add(arg);
            }
            // Only passed when wanted: Windows PowerShell can drop an empty argument and shift the ones after it
            if (relaunch)
            {
                psi.ArgumentList.Add("-Relaunch");
                psi.ArgumentList.Add(exe);
            }
            _pendingInstaller = Process.Start(psi);
        }

        private const string InstallerScript = """
            param([int]$WaitPid, [string]$Source, [string]$Destination, [string]$Marker, [string]$Relaunch, [string]$Log)
            $ErrorActionPreference = 'Stop'
            function Write-Log([string]$Message) { Add-Content -LiteralPath $Log -Value ("[{0:yyyy-MM-dd HH:mm:ss}] {1}" -f (Get-Date), $Message) }
            try {
                $lex = Get-Process -Id $WaitPid -ErrorAction SilentlyContinue
                if ($lex) { $lex.WaitForExit() }

                # Nothing may still be running from the folder being replaced.
                $destinationPrefix = $Destination.TrimEnd('\') + '\'
                $deadline = (Get-Date).AddMinutes(2)
                do {
                    $busy = @(Get-Process LegendaryExplorer, LEX.SwarmBridge -ErrorAction SilentlyContinue | Where-Object {
                        try { $_.Path -and $_.Path.StartsWith($destinationPrefix, [StringComparison]::OrdinalIgnoreCase) } catch { $false } })
                    if ($busy.Count -eq 0) { break }
                    Start-Sleep -Milliseconds 500
                } while ((Get-Date) -lt $deadline)
                if ($busy.Count -gt 0) { throw "Legendary Explorer is still running from $Destination, so the new build was not installed." }

                if (-not (Test-Path -LiteralPath $Marker)) { throw "The staged build in $Source is incomplete, so it was not installed." }

                Write-Log "Installing $Source -> $Destination"
                $markerName = Split-Path -Leaf $Marker
                & robocopy.exe $Source $Destination /E /R:10 /W:1 /NP /NDL /NJH /NJS /XF $markerName | Out-File -LiteralPath $Log -Append -Encoding utf8
                if ($LASTEXITCODE -ge 8) { throw "Copying the new build failed (robocopy exit code $LASTEXITCODE). Some files may not have been updated; build again from Settings > Development." }
                Remove-Item -LiteralPath $Marker
                Write-Log 'Installed the staged build.'
                if ($Relaunch) { Start-Process -FilePath $Relaunch }
            }
            catch {
                Write-Log "FAILED: $_"
                Add-Type -AssemblyName PresentationFramework
                [System.Windows.MessageBox]::Show("Legendary Explorer could not install the new build:`n`n$_`n`nLog: $Log", 'Build LEX', 'OK', 'Warning') | Out-Null
                if ($Relaunch -and (Test-Path -LiteralPath $Relaunch)) { Start-Process -FilePath $Relaunch }
            }
            """;

        #endregion
    }
}
