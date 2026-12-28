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

        /// <summary>Resolves the configured repository path, falling back to auto-detection from the running build folder.</summary>
        public static string ResolveRepositoryRoot(string configuredPath, string baseDirectory = null)
        {
            if (!string.IsNullOrWhiteSpace(configuredPath))
            {
                return GitClient.FindLexRepositoryRoot(configuredPath);
            }
            return GitClient.FindLexRepositoryRoot(baseDirectory ?? AppContext.BaseDirectory);
        }

        /// <summary>
        /// Returns the full paths of executables that belong to this fork checkout (the current executable plus Debug/Release build outputs).
        /// </summary>
        public static IReadOnlyList<string> GetCandidateExecutablePaths(string currentExecutablePath, string repositoryRoot)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var paths = new List<string>();
            void AddPath(string path)
            {
                if (string.IsNullOrWhiteSpace(path)) return;
                try
                {
                    var full = Path.GetFullPath(path);
                    if (full.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && seen.Add(full))
                    {
                        paths.Add(full);
                    }
                }
                catch
                {
                    // Ignore malformed path
                }
            }

            AddPath(currentExecutablePath);
            if (!string.IsNullOrWhiteSpace(repositoryRoot))
            {
                try
                {
                    var project = GetPaths(repositoryRoot, "Debug", "").Project;
                    if (File.Exists(project))
                    {
                        var tfm = ReadTargetFramework(project);
                        foreach (var configuration in new[] { "Debug", "Release" })
                        {
                            var buildPaths = GetPaths(repositoryRoot, configuration, tfm);
                            AddPath(Path.Combine(buildPaths.OutputDirectory, $"{ProjectName}.exe"));
                        }
                    }
                }
                catch
                {
                    // Fall back to the running executable path alone
                }
            }
            return paths;
        }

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

            // Read the SDK directory directly first (~0.2ms) instead of spawning `dotnet --list-sdks` (~500ms).
            string sdk = DetectSdkVersionFromDirectory(Path.Combine(Path.GetDirectoryName(dotnet) ?? "", "sdk"), requiredMajor);
            if (sdk == null)
            {
                var sdks = await DevProcess.RunAsync(dotnet, new[] { "--list-sdks" }, null).ConfigureAwait(false);
                var sdkVersions = sdks.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(l => l.Split(' ')[0]).ToList();
                sdk = SelectCompatibleSdkVersion(sdkVersions, requiredMajor);
                if (sdk == null)
                {
                    throw new InvalidOperationException($"{targetFramework} needs the .NET {requiredMajor} SDK, but only these are installed: " +
                        $"{(sdkVersions.Count == 0 ? "none" : string.Join(", ", sdkVersions))}. Install it from https://dotnet.microsoft.com/download.");
                }
            }

            string msbuild = ReadCachedMSBuildPath();
            if (msbuild == null)
            {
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
                    if (msbuild != null) WriteCachedMSBuildPath(msbuild);
                }
            }
            string notes = null;
            if (msbuild == null)
            {
                notes = "Visual Studio's MSBuild with the C++ tools was not found, so the native TexConverter and LightmassNative projects are not rebuilt; " +
                        "their existing binaries are used.";
            }

            return new LexToolchain(msbuild, dotnet, sdk, targetFramework, notes);
        }

        internal static string DetectSdkVersionFromDirectory(string sdkRootDirectory, int requiredMajor)
        {
            if (string.IsNullOrWhiteSpace(sdkRootDirectory) || !Directory.Exists(sdkRootDirectory)) return null;
            try
            {
                var names = Directory.EnumerateDirectories(sdkRootDirectory)
                    .Select(Path.GetFileName)
                    .Where(name => !string.IsNullOrWhiteSpace(name))
                    .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                return SelectCompatibleSdkVersion(names, requiredMajor);
            }
            catch
            {
                return null;
            }
        }

        private static string SelectCompatibleSdkVersion(IEnumerable<string> versions, int requiredMajor) =>
            versions.LastOrDefault(v => int.TryParse(v.Split('.')[0], out var major) && major >= requiredMajor);

        private static string ToolchainCacheFile => Path.Combine(Path.GetTempPath(), "LegendaryExplorer", "msbuild-path.txt");

        private static string ReadCachedMSBuildPath()
        {
            try
            {
                if (!File.Exists(ToolchainCacheFile)) return null;
                var cached = File.ReadAllText(ToolchainCacheFile).Trim();
                return File.Exists(cached) ? cached : null;
            }
            catch
            {
                return null;
            }
        }

        private static void WriteCachedMSBuildPath(string msbuildPath)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(ToolchainCacheFile)!);
                File.WriteAllText(ToolchainCacheFile, msbuildPath);
            }
            catch
            {
                // Cache is purely an optimization
            }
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

        private static readonly Regex ProjectReferenceRegex = new(@"<ProjectReference\s+[^>]*Include\s*=\s*""([^""]+\.csproj)""", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex AssemblyNameRegex = new(@"<AssemblyName>\s*([^<$]+?)\s*</AssemblyName>", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex SolutionProjectEntryRegex = new(@"^Project\(""[^""]+""\)\s*=\s*""[^""]+""\s*,\s*""([^""]+)""\s*,\s*""(\{[0-9A-Fa-f\-]+\})""", RegexOptions.Compiled | RegexOptions.Multiline);
        private static readonly HashSet<string> IgnoredSourceDirectories = new(StringComparer.OrdinalIgnoreCase)
        {
            "bin", "obj", ".git", ".vs", "x64", "packages", "node_modules"
        };
        private static readonly HashSet<string> IgnoredIntermediateSubdirectories = new(StringComparer.OrdinalIgnoreCase)
        {
            "ref", "refint"
        };

        /// <summary>
        /// True when NuGet restore must run (only when project.assets.json is missing).
        /// NuGet does not update project.assets.json timestamps on no-op restores, so comparing .csproj mtimes
        /// against project.assets.json would falsely force a slow solution-wide restore on every build.
        /// If package references changed, <see cref="DevelopmentService"/> detects NETSDK1004/NETSDK1064 and retries with restore.
        /// </summary>
        public static bool NeedsRestore(LexBuildPaths paths)
        {
            if (paths == null || string.IsNullOrWhiteSpace(paths.ProjectDirectory)) return true;
            var assetsFile = Path.Combine(paths.ProjectDirectory, "obj", "project.assets.json");
            return !File.Exists(assetsFile);
        }

        /// <summary>
        /// Fast up-to-date check for LegendaryExplorer's dependency projects (matching Visual Studio's Fast Up-To-Date Check).
        /// Each native project is checked against its own output DLL, and managed ProjectReference projects are checked against
        /// LegendaryExplorer's last intermediate DLL. Returns true when all dependencies are up to date so MSBuild can build
        /// LegendaryExplorer.csproj directly without evaluating Wwiser, Core, TexConverter, LightmassNative, etc.
        /// </summary>
        public static bool AreDependencyProjectsUpToDate(LexBuildPaths paths)
        {
            if (paths == null || string.IsNullOrWhiteSpace(paths.ProjectDirectory) || string.IsNullOrWhiteSpace(paths.Solution))
            {
                return false;
            }

            try
            {
                string intermediateDll = Path.Combine(paths.ProjectDirectory, "obj", "x64", paths.Configuration, paths.TargetFramework, $"{ProjectName}.dll");
                if (!File.Exists(intermediateDll)) return false;

                string solutionDir = Path.GetDirectoryName(paths.Solution);
                if (string.IsNullOrWhiteSpace(solutionDir)) return false;

                string nativeConfig = paths.Configuration == "Release" ? "WinRelease" : "WinDebug";
                string texConverterDll = Path.Combine(solutionDir, "LegendaryExplorerCore", "Libraries", "Windows", "TexConverter.dll");
                string lightmassDll = Path.Combine(solutionDir, "LightmassNative", "bin", "x64", nativeConfig, "LightmassNative.dll");
                if (!File.Exists(texConverterDll) || !File.Exists(lightmassDll)) return false;

                // Check each native C++ project against its own output DLL timestamp (native DLLs are rarely rebuilt).
                string texConverterDir = Path.Combine(solutionDir, "TexConverter");
                if (Directory.Exists(texConverterDir) && HasAnyFileNewerThan(texConverterDir, File.GetLastWriteTimeUtc(texConverterDll)))
                {
                    return false;
                }
                string lightmassDir = Path.Combine(solutionDir, "LightmassNative");
                if (Directory.Exists(lightmassDir) && HasAnyFileNewerThan(lightmassDir, File.GetLastWriteTimeUtc(lightmassDll)))
                {
                    return false;
                }

                // Check all transitive managed ProjectReference directories against both LegendaryExplorer's last compile time
                // and each dependency's own intermediate DLL for its solution configuration/platform (so a fast-path build or a
                // mismatched-platform dotnet test build cannot mask a stale dependency DLL, and stale x64 artifacts cannot
                // poison AnyCPU projects like ME3Tweaks.Wwiser or LE1GalaxyMapEditor.Rendering).
                DateTime managedBaselineUtc = File.GetLastWriteTimeUtc(intermediateDll);
                var depProjects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                CollectReferencedProjects(paths.Project, depProjects, new HashSet<string>(StringComparer.OrdinalIgnoreCase));

                var solutionConfigs = new Dictionary<string, SolutionProjectConfig>(StringComparer.OrdinalIgnoreCase);
                foreach (var entry in ReadSolutionProjectConfigurations(paths.Solution, paths.Configuration))
                {
                    if (!string.IsNullOrWhiteSpace(entry.AbsolutePath))
                    {
                        solutionConfigs[entry.AbsolutePath] = entry;
                    }
                }

                foreach (string depProject in depProjects)
                {
                    string dir = Path.GetDirectoryName(depProject);
                    if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;

                    DateTime depBaselineUtc = managedBaselineUtc;
                    solutionConfigs.TryGetValue(Path.GetFullPath(depProject), out var depConfig);
                    DateTime? depIntermediateUtc = TryGetDependencyIntermediateWriteTimeUtc(
                        depProject,
                        depConfig?.Configuration ?? paths.Configuration,
                        depConfig?.Platform);
                    if (depIntermediateUtc.HasValue && depIntermediateUtc.Value < depBaselineUtc)
                    {
                        depBaselineUtc = depIntermediateUtc.Value;
                    }

                    if (HasAnyFileNewerThan(dir, depBaselineUtc))
                    {
                        return false;
                    }
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static DateTime? TryGetDependencyIntermediateWriteTimeUtc(string projectFile, string configuration, string platform = null)
        {
            string projectDir = Path.GetDirectoryName(projectFile);
            string assemblyName = ReadAssemblyName(projectFile);
            if (string.IsNullOrWhiteSpace(projectDir) || string.IsNullOrWhiteSpace(assemblyName)) return null;

            bool isAnyCpu = string.Equals(platform, "AnyCPU", StringComparison.OrdinalIgnoreCase);
            string[] candidateRoots = isAnyCpu
                ? new[]
                {
                    Path.Combine(projectDir, "obj", configuration),
                    Path.Combine(projectDir, "obj", "x64", configuration),
                }
                : new[]
                {
                    Path.Combine(projectDir, "obj", string.IsNullOrWhiteSpace(platform) ? "x64" : platform, configuration),
                    Path.Combine(projectDir, "obj", configuration),
                };

            string assemblyFileName = $"{assemblyName}.dll";
            foreach (string root in candidateRoots)
            {
                if (!Directory.Exists(root)) continue;
                DateTime? newestMatch = null;
                foreach (string dll in EnumerateIntermediateAssemblies(root, assemblyFileName))
                {
                    DateTime writeTime = File.GetLastWriteTimeUtc(dll);
                    if (!newestMatch.HasValue || writeTime > newestMatch.Value)
                    {
                        newestMatch = writeTime;
                    }
                }
                if (newestMatch.HasValue)
                {
                    return newestMatch.Value;
                }
            }

            return null;
        }

        private static string ReadAssemblyName(string projectFile)
        {
            if (File.Exists(projectFile))
            {
                Match match = AssemblyNameRegex.Match(File.ReadAllText(projectFile));
                if (match.Success && !string.IsNullOrWhiteSpace(match.Groups[1].Value))
                {
                    return match.Groups[1].Value.Trim();
                }
            }
            return Path.GetFileNameWithoutExtension(projectFile);
        }

        private static IEnumerable<string> EnumerateIntermediateAssemblies(string directory, string assemblyFileName)
        {
            string directMatch = Path.Combine(directory, assemblyFileName);
            if (File.Exists(directMatch))
            {
                yield return directMatch;
            }

            // Skip reference assembly folders (ref, refint): MSBuild preserves older timestamps on ref\<Assembly>.dll
            // when a rebuild only changes implementation details without altering public metadata.
            foreach (string subDir in Directory.EnumerateDirectories(directory))
            {
                if (IgnoredIntermediateSubdirectories.Contains(Path.GetFileName(subDir))) continue;

                foreach (string nested in EnumerateIntermediateAssemblies(subDir, assemblyFileName))
                {
                    yield return nested;
                }
            }
        }

        private static void CollectReferencedProjects(string projectFile, HashSet<string> projectFiles, HashSet<string> visitedProjects)
        {
            string fullProject = Path.GetFullPath(projectFile);
            if (!visitedProjects.Add(fullProject) || !File.Exists(fullProject)) return;

            string projectDir = Path.GetDirectoryName(fullProject);
            if (string.IsNullOrWhiteSpace(projectDir)) return;

            string content = File.ReadAllText(fullProject);
            foreach (Match match in ProjectReferenceRegex.Matches(content))
            {
                string referencedPath = Path.GetFullPath(Path.Combine(projectDir, match.Groups[1].Value));
                if (File.Exists(referencedPath))
                {
                    projectFiles.Add(referencedPath);
                }
                CollectReferencedProjects(referencedPath, projectFiles, visitedProjects);
            }
        }

        private static bool HasAnyFileNewerThan(string directory, DateTime thresholdUtc)
        {
            foreach (string file in Directory.EnumerateFiles(directory))
            {
                if (File.GetLastWriteTimeUtc(file) > thresholdUtc) return true;
            }
            foreach (string subDir in Directory.EnumerateDirectories(directory))
            {
                string name = Path.GetFileName(subDir);
                if (IgnoredSourceDirectories.Contains(name)) continue;
                if (HasAnyFileNewerThan(subDir, thresholdUtc)) return true;
            }
            return false;
        }

        /// <summary>
        /// True when LegendaryExplorer's cached WPF markup outputs (.g.cs and .g.resources) are completely up to date
        /// so a .cs-only Debug edit can skip MarkupCompilePass1, GenerateTemporaryTargetAssembly (_wpftmp), and MarkupCompilePass2.
        /// Caller must ensure dependency projects are already up to date.
        /// </summary>
        public static bool CanSkipMarkupCompile(LexBuildPaths paths)
        {
            if (paths == null || string.IsNullOrWhiteSpace(paths.ProjectDirectory)) return false;

            try
            {
                string objDir = Path.Combine(paths.ProjectDirectory, "obj", "x64", paths.Configuration, paths.TargetFramework);
                string genManifest = Path.Combine(objDir, "_lex_markup_generated.txt");
                string inputsManifest = Path.Combine(objDir, "_lex_markup_inputs.txt");
                string markupCache = Path.Combine(objDir, $"{ProjectName}_MarkupCompile.cache");
                string gResources = Path.Combine(objDir, $"{ProjectName}.g.resources");

                if (!File.Exists(genManifest) || !File.Exists(inputsManifest) || !File.Exists(markupCache) || !File.Exists(gResources))
                {
                    return false;
                }

                DateTime cacheUtc = File.GetLastWriteTimeUtc(markupCache);
                DateTime gResourcesUtc = File.GetLastWriteTimeUtc(gResources);
                DateTime minMarkupUtc = cacheUtc < gResourcesUtc ? cacheUtc : gResourcesUtc;

                bool hasGenerated = false;
                foreach (string line in File.ReadLines(genManifest))
                {
                    string path = line.Trim();
                    if (path.Length == 0) continue;
                    hasGenerated = true;
                    if (!File.Exists(path)) return false;
                }
                if (!hasGenerated) return false;

                bool hasInputs = false;
                foreach (string line in File.ReadLines(inputsManifest))
                {
                    string path = line.Trim();
                    if (path.Length == 0) continue;
                    hasInputs = true;
                    if (!File.Exists(path)) return false;
                    DateTime inputUtc = File.GetLastWriteTimeUtc(path);
                    DateTime thresholdUtc = path.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase) ? cacheUtc : gResourcesUtc;
                    if (inputUtc > thresholdUtc) return false;
                }
                if (!hasInputs) return false;

                // Any modified/added non-.cs file (new .xaml, edited .csproj, new/edited Resource image/font, .tt, etc.)
                // invalidates cached markup outputs.
                return !HasAnyNonCsFileNewerThan(paths.ProjectDirectory, cacheUtc, minMarkupUtc);
            }
            catch
            {
                return false;
            }
        }

        private static bool HasAnyNonCsFileNewerThan(string directory, DateTime xamlThresholdUtc, DateTime otherThresholdUtc)
        {
            foreach (string file in Directory.EnumerateFiles(directory))
            {
                if (file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) continue;
                DateTime thresholdUtc = file.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase) ? xamlThresholdUtc : otherThresholdUtc;
                if (File.GetLastWriteTimeUtc(file) > thresholdUtc) return true;
            }
            foreach (string subDir in Directory.EnumerateDirectories(directory))
            {
                string name = Path.GetFileName(subDir);
                if (IgnoredSourceDirectories.Contains(name)) continue;
                if (HasAnyNonCsFileNewerThan(subDir, xamlThresholdUtc, otherThresholdUtc)) return true;
            }
            return false;
        }

        private sealed record SolutionProjectConfig(string Guid, string AbsolutePath, string Configuration, string Platform);

        private static List<SolutionProjectConfig> ReadSolutionProjectConfigurations(string solutionFile, string configuration, string platform = "x64")
        {
            var results = new List<SolutionProjectConfig>();
            if (string.IsNullOrWhiteSpace(solutionFile) || !File.Exists(solutionFile)) return results;
            string solutionDir = Path.GetDirectoryName(solutionFile);
            if (string.IsNullOrWhiteSpace(solutionDir)) return results;

            string slnText = File.ReadAllText(solutionFile);
            var projectPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match m in SolutionProjectEntryRegex.Matches(slnText))
            {
                string rel = m.Groups[1].Value;
                if (rel.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) || rel.EndsWith(".vcxproj", StringComparison.OrdinalIgnoreCase))
                {
                    projectPaths[m.Groups[2].Value] = Path.GetFullPath(Path.Combine(solutionDir, rel));
                }
            }

            var activeCfgRegex = new Regex(
                $@"^\s*(\{{[0-9A-Fa-f\-]+\}})\.{Regex.Escape(configuration)}\|{Regex.Escape(platform)}\.ActiveCfg\s*=\s*([^|\r\n]+)\|([^\r\n]+)",
                RegexOptions.Multiline | RegexOptions.IgnoreCase);

            foreach (Match m in activeCfgRegex.Matches(slnText))
            {
                string guid = m.Groups[1].Value;
                string cfg = m.Groups[2].Value.Trim();
                string plat = m.Groups[3].Value.Trim();
                if (string.Equals(plat, "Any CPU", StringComparison.OrdinalIgnoreCase)) plat = "AnyCPU";
                projectPaths.TryGetValue(guid, out string absPath);
                results.Add(new SolutionProjectConfig(guid, absPath ?? "", cfg, plat));
            }

            return results;
        }

        /// <summary>
        /// Builds the CurrentSolutionConfigurationContents XML that Visual Studio passes when building a single .csproj directly,
        /// preserving exact solution configuration/platform mappings (e.g. AnyCPU for Wwiser/BinarySerializer) so the build shares
        /// Visual Studio's incremental obj cache with zero rebuild thrashing.
        /// </summary>
        internal static string BuildSolutionConfigurationContents(string solutionFile, string configuration, string platform = "x64")
        {
            var configs = ReadSolutionProjectConfigurations(solutionFile, configuration, platform);
            if (configs.Count == 0) return null;
            var entries = configs.Select(c =>
                $"<ProjectConfiguration Project='{c.Guid}' AbsolutePath='{c.AbsolutePath}' BuildProjectInSolution='True'>{c.Configuration}|{c.Platform}</ProjectConfiguration>");
            return $"<SolutionConfiguration>{string.Join("", entries)}</SolutionConfiguration>";
        }

        private static string WriteSolutionConfigResponseFile(string solutionDir, string solutionConfigurationContents)
        {
            string dir = Path.Combine(Path.GetTempPath(), "LegendaryExplorer");
            Directory.CreateDirectory(dir);
            string rspPath = Path.Combine(dir, "lex-build-solution-cfg.rsp");
            File.WriteAllLines(rspPath, new[]
            {
                $"\"-p:SolutionDir={Path.TrimEndingDirectorySeparator(solutionDir)}{Path.DirectorySeparatorChar}\"",
                $"\"-p:CurrentSolutionConfigurationContents={solutionConfigurationContents}\""
            });
            return rspPath;
        }

        public static (string executable, List<string> arguments) GetBuildCommand(LexToolchain toolchain, LexBuildPaths paths, bool staged, bool? restore = null, bool buildProjectReferences = true, bool skipMarkupCompile = false)
        {
            bool shouldRestore = restore ?? NeedsRestore(paths);
            bool debugFastPath = !buildProjectReferences && string.Equals(paths.Configuration, "Debug", StringComparison.OrdinalIgnoreCase);
            var args = new List<string>();
            string exe;
            if (toolchain.UsesVisualStudioMSBuild)
            {
                exe = toolchain.MSBuild;
                string solutionCfg = !buildProjectReferences && !shouldRestore
                    ? BuildSolutionConfigurationContents(paths.Solution, paths.Configuration)
                    : null;

                if (solutionCfg != null)
                {
                    // Match Visual Studio's Fast Up-To-Date Check path: build LegendaryExplorer.csproj directly with the solution's
                    // configuration map so unchanged dependency projects (Wwiser, Core, TexConverter, LightmassNative, etc.) are skipped completely.
                    args.Add(paths.Project);
                    args.Add($"@{WriteSolutionConfigResponseFile(Path.GetDirectoryName(paths.Solution)!, solutionCfg)}");
                }
                else
                {
                    // Full solution target builds dependencies too, including native C++ projects (TexConverter, LightmassNative).
                    args.Add(paths.Solution);
                    args.Add($"-t:{ProjectName}");
                }
            }
            else
            {
                exe = toolchain.Dotnet;
                args.Add("build");
                args.Add(paths.Project);
                if (!shouldRestore)
                {
                    args.Add("--no-restore");
                }
            }
            if (shouldRestore)
            {
                args.Add("-restore");
            }
            args.AddRange(new[]
            {
                "-m",
                "-nologo",
                "-v:minimal",
                "-clp:NoSummary;ForceNoAlign",
                $"-p:Configuration={paths.Configuration}",
                "-p:Platform=x64",
                // Match Visual Studio's BuildingInsideVisualStudio behavior: don't replay cached NU1901/NU1902/NU1903/NU1510 warnings from project.assets.json.
                "-p:EmitAssetsLogMessages=false",
            });
            if (!buildProjectReferences)
            {
                args.Add("-p:BuildProjectReferences=false");
            }
            if (debugFastPath)
            {
                // Skip diagnostic analyzers (source generators still run) and reference assembly emission on local Debug fast-path builds.
                args.Add("-p:RunAnalyzers=false");
                args.Add("-p:ProduceReferenceAssembly=false");
                if (skipMarkupCompile)
                {
                    args.Add("-p:LexSkipMarkupCompile=true");
                }
            }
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
        public static void CancelPendingInstall(LexBuildPaths paths = null)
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
            if (paths != null && File.Exists(paths.StagingCompleteMarker)) File.Delete(paths.StagingCompleteMarker);
        }

        public static bool HasPendingInstall => _pendingInstaller is { HasExited: false };

        public static void MarkStagingComplete(LexBuildPaths paths) =>
            File.WriteAllText(paths.StagingCompleteMarker, DateTime.Now.ToString("O"));

        /// <summary>
        /// Starts a hidden helper that waits for this LEX to exit, then launches <paramref name="executablePath"/>.
        /// Used when a non-staged build finishes while LEX is running, so the new instance starts after the single-instance lock is released.
        /// </summary>
        public static void ScheduleRelaunchAfterExit(string executablePath, string logFile)
        {
            CancelPendingInstall();

            var scriptDir = Path.Combine(Path.GetTempPath(), "LegendaryExplorer");
            Directory.CreateDirectory(scriptDir);
            var script = Path.Combine(scriptDir, "RelaunchAfterExit.ps1");
            File.WriteAllText(script, RelaunchScript);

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
                         "-Relaunch", executablePath,
                         "-Log", logFile,
                     })
            {
                psi.ArgumentList.Add(arg);
            }
            _pendingInstaller = Process.Start(psi);
        }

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

        private const string RelaunchScript = """
            param([int]$WaitPid, [string]$Relaunch, [string]$Log)
            $ErrorActionPreference = 'Stop'
            function Write-Log([string]$Message) { Add-Content -LiteralPath $Log -Value ("[{0:yyyy-MM-dd HH:mm:ss}] {1}" -f (Get-Date), $Message) }
            try {
                $lex = Get-Process -Id $WaitPid -ErrorAction SilentlyContinue
                if ($lex) { $lex.WaitForExit() }
                Write-Log "Launching $Relaunch"
                Start-Process -FilePath $Relaunch -WorkingDirectory (Split-Path -Parent $Relaunch)
            }
            catch {
                Write-Log "FAILED: $_"
                Add-Type -AssemblyName PresentationFramework
                [System.Windows.MessageBox]::Show("Legendary Explorer could not launch the new build:`n`n$_`n`nLog: $Log", 'Build LEX', 'OK', 'Warning') | Out-Null
            }
            """;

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
                    Start-Sleep -Milliseconds 100
                } while ((Get-Date) -lt $deadline)
                if ($busy.Count -gt 0) { throw "Legendary Explorer is still running from $Destination, so the new build was not installed." }

                if (-not (Test-Path -LiteralPath $Marker)) { throw "The staged build in $Source is incomplete, so it was not installed." }

                Write-Log "Installing $Source -> $Destination"
                $markerName = Split-Path -Leaf $Marker
                & robocopy.exe $Source $Destination /E /MT:8 /R:10 /W:1 /NP /NDL /NJH /NJS /XF $markerName | Out-File -LiteralPath $Log -Append -Encoding utf8
                if ($LASTEXITCODE -ge 8) { throw "Copying the new build failed (robocopy exit code $LASTEXITCODE). Some files may not have been updated; build again from Settings > Development." }
                Remove-Item -LiteralPath $Marker
                Write-Log 'Installed the staged build.'
                if ($Relaunch) { Start-Process -FilePath $Relaunch -WorkingDirectory (Split-Path -Parent $Relaunch) }
            }
            catch {
                Write-Log "FAILED: $_"
                Add-Type -AssemblyName PresentationFramework
                [System.Windows.MessageBox]::Show("Legendary Explorer could not install the new build:`n`n$_`n`nLog: $Log", 'Build LEX', 'OK', 'Warning') | Out-Null
                if ($Relaunch -and (Test-Path -LiteralPath $Relaunch)) { Start-Process -FilePath $Relaunch -WorkingDirectory (Split-Path -Parent $Relaunch) }
            }
            """;

        #endregion
    }
}
