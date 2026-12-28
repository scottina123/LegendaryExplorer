using System;
using System.CommandLine.Parsing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Shell;
using System.Windows.Threading;
using LegendaryExplorer.MainWindow;
using LegendaryExplorer.MainWindow.Development;
using LegendaryExplorer.Startup;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;

namespace LegendaryExplorer.Tests.MainWindow;

[TestClass]
public class DevShellIntegrationTests
{
    [TestMethod]
    public void RecognizesRebuildAndLaunchCommandLineFlag()
    {
        Assert.IsTrue(CommandLineArgs.IsRebuildAndLaunchRequest(["LegendaryExplorer.exe", "--rebuild-and-launch"]));
        Assert.IsTrue(CommandLineArgs.IsRebuildAndLaunchRequest(["--REBUILD-AND-LAUNCH"]));
        Assert.IsFalse(CommandLineArgs.IsRebuildAndLaunchRequest(["-o", "test.pcc"]));
        Assert.IsFalse(CommandLineArgs.IsRebuildAndLaunchRequest(Array.Empty<string>()));
        Assert.IsFalse(CommandLineArgs.IsRebuildAndLaunchRequest(null));

        var root = CommandLineArgs.CreateCLIHandler();
        ParseResult parsed = new Parser(root).Parse([CommandLineArgs.RebuildAndLaunchOption]);
        Assert.IsEmpty(parsed.Errors, "CLI parser must accept --rebuild-and-launch without errors.");
        Assert.IsNotNull(parsed.FindResultFor(root.Options.Single(o => o.HasAlias(CommandLineArgs.RebuildAndLaunchOption))));
    }

    [TestMethod]
    public void ResolvesRepositoryRootAndCandidateExecutables()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "LEXShellTest-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(tempRoot, ".git"));
            string projectDir = Path.Combine(tempRoot, "LegendaryExplorer", "LegendaryExplorer");
            Directory.CreateDirectory(projectDir);
            File.WriteAllText(Path.Combine(tempRoot, "LegendaryExplorer", "LegendaryExplorer.sln"), "");
            File.WriteAllText(Path.Combine(projectDir, "LegendaryExplorer.csproj"),
                "<Project><PropertyGroup><TargetFramework>net10.0-windows</TargetFramework></PropertyGroup></Project>");

            string debugExe = Path.Combine(projectDir, "bin", "x64", "WinDebug", "net10.0-windows", "LegendaryExplorer.exe");
            string releaseExe = Path.Combine(projectDir, "bin", "x64", "WinRelease", "net10.0-windows", "LegendaryExplorer.exe");
            string customExe = Path.Combine(tempRoot, "CustomOut", "LegendaryExplorer.exe");

            Assert.AreEqual(Path.GetFullPath(tempRoot), LexBuilder.ResolveRepositoryRoot(tempRoot, Path.GetTempPath()));
            Assert.AreEqual(Path.GetFullPath(tempRoot), LexBuilder.ResolveRepositoryRoot("", Path.GetDirectoryName(debugExe)));
            Assert.IsNull(LexBuilder.ResolveRepositoryRoot("", Path.GetTempPath()));

            var candidates = LexBuilder.GetCandidateExecutablePaths(customExe, tempRoot);
            CollectionAssert.AreEquivalent(
                new[] { Path.GetFullPath(customExe), Path.GetFullPath(debugExe), Path.GetFullPath(releaseExe) },
                candidates.ToArray());

            var deduped = LexBuilder.GetCandidateExecutablePaths(debugExe, tempRoot);
            CollectionAssert.AreEquivalent(
                new[] { Path.GetFullPath(debugExe), Path.GetFullPath(releaseExe) },
                deduped.ToArray());
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [TestMethod]
    public void CreatesJumpListWithRebuildTaskOnlyWhenEnabled()
    {
        string exe = @"C:\src\LEX\LegendaryExplorer\LegendaryExplorer\bin\x64\WinDebug\net10.0-windows\LegendaryExplorer.exe";
        string icon = @"C:\src\LEX\LegendaryExplorer\LegendaryExplorer\bin\x64\WinDebug\net10.0-windows\LEX_Taskbar_FullSize.ico";

        JumpList enabledList = DevShellIntegration.CreateJumpList(true, exe, icon);
        Assert.HasCount(1, enabledList.JumpItems);
        var task = (JumpTask)enabledList.JumpItems[0];
        Assert.AreEqual(DevShellIntegration.RebuildAndLaunchTitle, task.Title);
        Assert.AreEqual(exe, task.ApplicationPath);
        Assert.AreEqual(CommandLineArgs.RebuildAndLaunchOption, task.Arguments);
        Assert.AreEqual(icon, task.IconResourcePath);
        Assert.AreEqual(0, task.IconResourceIndex);
        Assert.AreEqual(Path.GetDirectoryName(exe), task.WorkingDirectory);

        JumpList disabledList = DevShellIntegration.CreateJumpList(false, exe, icon);
        Assert.IsEmpty(disabledList.JumpItems);
    }

    [TestMethod]
    public void BuildsAppliesToFilterAndSyncsExplorerRegistryVerbs()
    {
        string exeDebug = @"C:\src\LEX\bin\x64\WinDebug\net10.0-windows\LegendaryExplorer.exe";
        string exeRelease = @"C:\src\LEX\bin\x64\WinRelease\net10.0-windows\LegendaryExplorer.exe";
        string icon = @"C:\src\LEX\bin\x64\WinDebug\net10.0-windows\LEX_Taskbar_FullSize.ico";

        string appliesTo = DevShellIntegration.BuildAppliesToExpression("System.ParsingPath", new[] { exeDebug, exeRelease, exeDebug.ToLowerInvariant() });
        Assert.AreEqual(
            $"System.ParsingPath:=\"{exeDebug}\" OR System.ParsingPath:=\"{exeRelease}\"",
            appliesTo);

        string testSubKey = $@"Software\LegendaryExplorerTests\{Guid.NewGuid():N}";
        try
        {
            bool created = DevShellIntegration.UpdateExplorerContextMenus(
                enabled: true,
                executablePath: exeDebug,
                iconPath: icon,
                candidateExecutablePaths: new[] { exeDebug, exeRelease },
                rootKey: Registry.CurrentUser,
                classesSubKeyPath: testSubKey);
            Assert.IsTrue(created, "Initial registration should report registry changes.");

            bool secondPass = DevShellIntegration.UpdateExplorerContextMenus(
                enabled: true,
                executablePath: exeDebug,
                iconPath: icon,
                candidateExecutablePaths: new[] { exeDebug, exeRelease },
                rootKey: Registry.CurrentUser,
                classesSubKeyPath: testSubKey);
            Assert.IsFalse(secondPass, "Re-registering identical values must be a no-op.");

            using (var exeKey = Registry.CurrentUser.OpenSubKey($@"{testSubKey}\exefile\shell\{DevShellIntegration.ShellVerbName}"))
            using (var exeCmdKey = Registry.CurrentUser.OpenSubKey($@"{testSubKey}\exefile\shell\{DevShellIntegration.ShellVerbName}\command"))
            {
                Assert.IsNotNull(exeKey);
                Assert.IsNotNull(exeCmdKey);
                Assert.AreEqual(DevShellIntegration.RebuildAndLaunchTitle, exeKey.GetValue(null));
                Assert.AreEqual(DevShellIntegration.RebuildAndLaunchTitle, exeKey.GetValue("MUIVerb"));
                Assert.AreEqual($"\"{icon}\",0", exeKey.GetValue("Icon"));
                Assert.AreEqual($"System.ParsingPath:=\"{exeDebug}\" OR System.ParsingPath:=\"{exeRelease}\"", exeKey.GetValue("AppliesTo"));
                Assert.AreEqual($"\"%1\" {CommandLineArgs.RebuildAndLaunchOption}", exeCmdKey.GetValue(null));
            }

            using (var lnkKey = Registry.CurrentUser.OpenSubKey($@"{testSubKey}\lnkfile\shell\{DevShellIntegration.ShellVerbName}"))
            using (var lnkCmdKey = Registry.CurrentUser.OpenSubKey($@"{testSubKey}\lnkfile\shell\{DevShellIntegration.ShellVerbName}\command"))
            {
                Assert.IsNotNull(lnkKey);
                Assert.IsNotNull(lnkCmdKey);
                Assert.AreEqual(DevShellIntegration.RebuildAndLaunchTitle, lnkKey.GetValue("MUIVerb"));
                Assert.AreEqual($"\"{icon}\",0", lnkKey.GetValue("Icon"));
                Assert.AreEqual($"System.Link.TargetParsingPath:=\"{exeDebug}\" OR System.Link.TargetParsingPath:=\"{exeRelease}\"", lnkKey.GetValue("AppliesTo"));
                Assert.AreEqual($"\"{exeDebug}\" {CommandLineArgs.RebuildAndLaunchOption}", lnkCmdKey.GetValue(null));
            }

            bool removed = DevShellIntegration.UpdateExplorerContextMenus(
                enabled: false,
                executablePath: exeDebug,
                iconPath: icon,
                candidateExecutablePaths: Array.Empty<string>(),
                rootKey: Registry.CurrentUser,
                classesSubKeyPath: testSubKey);
            Assert.IsTrue(removed, "Disabling must remove previously registered verbs.");
            Assert.IsNull(Registry.CurrentUser.OpenSubKey($@"{testSubKey}\exefile\shell\{DevShellIntegration.ShellVerbName}"));
            Assert.IsNull(Registry.CurrentUser.OpenSubKey($@"{testSubKey}\lnkfile\shell\{DevShellIntegration.ShellVerbName}"));

            bool secondRemove = DevShellIntegration.UpdateExplorerContextMenus(
                enabled: false,
                executablePath: exeDebug,
                iconPath: icon,
                candidateExecutablePaths: Array.Empty<string>(),
                rootKey: Registry.CurrentUser,
                classesSubKeyPath: testSubKey);
            Assert.IsFalse(secondRemove, "Removing when already absent must be a no-op.");
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(testSubKey, throwOnMissingSubKey: false);
        }
    }

    [STATestMethod]
    public void RebuildLexWindowAndSettingsDevelopmentTabOpenCleanly()
    {
        EnsureWpfResources();

        RebuildLexWindow rebuildWindow = null;
        SettingsWindow settingsWindow = null;
        try
        {
            rebuildWindow = new RebuildLexWindow(autoStart: false)
            {
                Left = -10000, Top = -10000, ShowActivated = false, ShowInTaskbar = false
            };
            rebuildWindow.Show();
            FlushDispatcher();
            Assert.AreEqual("Rebuild LEX and Launch", rebuildWindow.Title);
            Assert.IsNotNull(rebuildWindow.FindName("LogList"));
            Assert.IsNotNull(rebuildWindow.FindName("CancelBuildButton"));
            Assert.IsNotNull(rebuildWindow.FindName("LaunchExistingButton"));

            settingsWindow = new SettingsWindow
            {
                Left = -10000, Top = -10000, ShowActivated = false, ShowInTaskbar = false
            };
            settingsWindow.Show();
            FlushDispatcher();
            var search = (TextBox)settingsWindow.FindName("SettingsSearchBox");
            var tabs = (TabControl)settingsWindow.FindName("SettingsTabs");
            search.Text = "analytics";
            FlushDispatcher();
            settingsWindow.SelectTab("Development");
            FlushDispatcher();
            Assert.AreEqual("", search.Text, "Selecting the Development tab should clear any active search filter.");
            Assert.AreEqual("Development", ((TabItem)tabs.SelectedItem).Header);
        }
        finally
        {
            rebuildWindow?.Close();
            settingsWindow?.Close();
        }
    }

    [TestMethod]
    public void BuildDateTimeUsesLatestAssemblyWriteTimeAndNeedsRestoreChecksAssetsFreshness()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "LEXBuildSpeedTest-" + Guid.NewGuid().ToString("N"));
        try
        {
            string olderFile = Path.Combine(tempRoot, "older.dll");
            string newerFile = Path.Combine(tempRoot, "newer.dll");
            Directory.CreateDirectory(tempRoot);
            File.WriteAllText(olderFile, "old");
            File.WriteAllText(newerFile, "new");
            DateTime t1 = new(2026, 12, 12, 20, 41, 0, DateTimeKind.Utc);
            DateTime t2 = new(2026, 12, 12, 23, 40, 0, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(olderFile, t1);
            File.SetLastWriteTimeUtc(newerFile, t2);

            Assert.AreEqual(t2, App.GetLatestAssemblyWriteTimeUtc([olderFile, newerFile, Path.Combine(tempRoot, "missing.dll")]));
            Assert.IsNull(App.GetLatestAssemblyWriteTimeUtc([Path.Combine(tempRoot, "missing.dll")]));

            string slnDir = Path.Combine(tempRoot, "LegendaryExplorer");
            string projDir = Path.Combine(slnDir, "LegendaryExplorer");
            string coreDir = Path.Combine(slnDir, "LegendaryExplorerCore");
            string texDir = Path.Combine(slnDir, "TexConverter");
            string lightmassDir = Path.Combine(slnDir, "LightmassNative");
            Directory.CreateDirectory(Path.Combine(projDir, "obj", "x64", "Debug", "net10.0-windows"));
            Directory.CreateDirectory(Path.Combine(coreDir, "Libraries", "Windows"));
            Directory.CreateDirectory(texDir);
            Directory.CreateDirectory(Path.Combine(lightmassDir, "bin", "x64", "WinDebug"));

            string slnPath = Path.Combine(slnDir, "LegendaryExplorer.sln");
            string projPath = Path.Combine(projDir, "LegendaryExplorer.csproj");
            string corePath = Path.Combine(coreDir, "LegendaryExplorerCore.csproj");
            string coreSrc = Path.Combine(coreDir, "CoreFile.cs");
            string texSrc = Path.Combine(texDir, "Tex.cpp");
            string wwiserDir = Path.Combine(tempRoot, "LegendaryExplorer", "submodules", "Wwiser.NET", "ME3Tweaks.Wwiser");
            Directory.CreateDirectory(wwiserDir);
            string wwiserPath = Path.Combine(wwiserDir, "ME3Tweaks.Wwiser.csproj");
            string wwiserSrc = Path.Combine(wwiserDir, "Wwiser.cs");
            File.WriteAllText(projPath,
                "<Project><ItemGroup>" +
                "<ProjectReference Include=\"..\\LegendaryExplorerCore\\LegendaryExplorerCore.csproj\" />" +
                "<ProjectReference Include=\"..\\submodules\\Wwiser.NET\\ME3Tweaks.Wwiser\\ME3Tweaks.Wwiser.csproj\" />" +
                "</ItemGroup></Project>");
            File.WriteAllText(corePath, "<Project />");
            File.WriteAllText(coreSrc, "class C {}");
            File.WriteAllText(wwiserPath, "<Project />");
            File.WriteAllText(wwiserSrc, "class W {}");
            File.WriteAllText(texSrc, "// cpp");
            File.WriteAllText(slnPath,
                "Project(\"{9A19103F-16F7-4668-BE54-9A1E7A4F7556}\") = \"LegendaryExplorer\", \"LegendaryExplorer\\LegendaryExplorer.csproj\", \"{11111111-1111-1111-1111-111111111111}\"\r\n" +
                "EndProject\r\n" +
                "Project(\"{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}\") = \"ME3Tweaks.Wwiser\", \"submodules\\Wwiser.NET\\ME3Tweaks.Wwiser\\ME3Tweaks.Wwiser.csproj\", \"{22222222-2222-2222-2222-222222222222}\"\r\n" +
                "EndProject\r\n" +
                "Global\r\n" +
                "\tGlobalSection(ProjectConfigurationPlatforms) = postSolution\r\n" +
                "\t\t{11111111-1111-1111-1111-111111111111}.Debug|x64.ActiveCfg = Debug|x64\r\n" +
                "\t\t{22222222-2222-2222-2222-222222222222}.Debug|x64.ActiveCfg = Debug|Any CPU\r\n" +
                "\tEndGlobalSection\r\n" +
                "EndGlobal\r\n");

            var paths = LexBuilder.GetPaths(tempRoot, "Debug", "net10.0-windows");
            Assert.IsTrue(LexBuilder.NeedsRestore(paths), "Missing project.assets.json must trigger restore.");
            Assert.IsFalse(LexBuilder.AreDependencyProjectsUpToDate(paths), "Missing build outputs must require dependency build.");

            string assetsPath = Path.Combine(projDir, "obj", "project.assets.json");
            File.WriteAllText(assetsPath, "{}");
            File.SetLastWriteTimeUtc(assetsPath, t1);
            File.SetLastWriteTimeUtc(projPath, t2);
            Assert.IsFalse(LexBuilder.NeedsRestore(paths), "Existing project.assets.json must skip restore even if csproj was edited (NuGet keeps assets mtime unchanged on no-op restores).");

            string intermediateDll = Path.Combine(projDir, "obj", "x64", "Debug", "net10.0-windows", "LegendaryExplorer.dll");
            string texDll = Path.Combine(coreDir, "Libraries", "Windows", "TexConverter.dll");
            string lightmassDll = Path.Combine(lightmassDir, "bin", "x64", "WinDebug", "LightmassNative.dll");
            File.WriteAllText(intermediateDll, "dll");
            File.WriteAllText(texDll, "dll");
            File.WriteAllText(lightmassDll, "dll");
            // Native DLLs are typically older than recent managed edits; each native project must be checked against its own DLL.
            DateTime oldNativeTime = t1.AddHours(-2);
            File.SetLastWriteTimeUtc(texSrc, oldNativeTime.AddMinutes(-10));
            File.SetLastWriteTimeUtc(texDll, oldNativeTime);
            File.SetLastWriteTimeUtc(lightmassDll, oldNativeTime);
            foreach (var src in new[] { corePath, coreSrc, wwiserPath, wwiserSrc }) File.SetLastWriteTimeUtc(src, t1);
            File.SetLastWriteTimeUtc(intermediateDll, t2);

            Assert.IsTrue(LexBuilder.AreDependencyProjectsUpToDate(paths), "Older unchanged native DLLs must not invalidate up-to-date managed dependencies.");

            string solCfg = LexBuilder.BuildSolutionConfigurationContents(slnPath, "Debug");
            Assert.IsNotNull(solCfg);
            StringAssert.Contains(solCfg, "{11111111-1111-1111-1111-111111111111}");
            StringAssert.Contains(solCfg, ">Debug|AnyCPU<", "Any CPU in .sln must normalize to AnyCPU for MSBuild.");

            var vs = new LexToolchain(@"C:\VS\MSBuild.exe", @"C:\dotnet\dotnet.exe", "10.0.401", "net10.0-windows", null);
            var (_, fastArgs) = LexBuilder.GetBuildCommand(vs, paths, staged: false, restore: false, buildProjectReferences: false, skipMarkupCompile: true);
            Assert.AreEqual(paths.Project, fastArgs[0], "When dependencies are up to date, MSBuild should build LegendaryExplorer.csproj directly with solution config.");
            Assert.IsTrue(fastArgs.Any(a => a.StartsWith("@")), "Direct project build must pass the solution configuration response file.");
            Assert.IsTrue(fastArgs.Contains("-p:EmitAssetsLogMessages=false"));
            Assert.IsTrue(fastArgs.Contains("-p:RunAnalyzers=false"));
            Assert.IsTrue(fastArgs.Contains("-p:ProduceReferenceAssembly=false"));
            Assert.IsTrue(fastArgs.Contains("-p:LexSkipMarkupCompile=true"));

            // Markup compile skip check: requires manifest + cache + .g.resources, allows .cs edits, invalidates on .xaml/.csproj/Resource edits or deletions.
            string objDir = Path.Combine(projDir, "obj", "x64", "Debug", "net10.0-windows");
            string xamlFile = Path.Combine(projDir, "MainWindow.xaml");
            string iconFile = Path.Combine(projDir, "icon.png");
            string csFile = Path.Combine(projDir, "MainWindow.xaml.cs");
            string gCsFile = Path.Combine(objDir, "MainWindow.g.cs");
            string genManifest = Path.Combine(objDir, "_lex_markup_generated.txt");
            string inputsManifest = Path.Combine(objDir, "_lex_markup_inputs.txt");
            string markupCache = Path.Combine(objDir, "LegendaryExplorer_MarkupCompile.cache");
            string gResources = Path.Combine(objDir, "LegendaryExplorer.g.resources");
            File.WriteAllText(xamlFile, "<Window />");
            File.WriteAllText(iconFile, "png");
            File.WriteAllText(csFile, "class MainWindow {}");
            File.WriteAllText(gCsFile, "// generated");
            File.WriteAllText(genManifest, gCsFile + Environment.NewLine);
            File.WriteAllText(inputsManifest, xamlFile + Environment.NewLine + iconFile + Environment.NewLine);
            File.WriteAllText(markupCache, "cache");
            File.WriteAllText(gResources, "res");
            File.SetLastWriteTimeUtc(projPath, t1);
            File.SetLastWriteTimeUtc(xamlFile, t1);
            File.SetLastWriteTimeUtc(iconFile, t1);
            File.SetLastWriteTimeUtc(csFile, t2.AddMinutes(5)); // Newer .cs edit must still allow skipping markup compile
            File.SetLastWriteTimeUtc(markupCache, t2);
            File.SetLastWriteTimeUtc(gResources, t2);
            Assert.IsTrue(LexBuilder.CanSkipMarkupCompile(paths), "Editing only a .cs file should allow skipping WPF markup compilation.");

            File.SetLastWriteTimeUtc(xamlFile, t2.AddMinutes(1));
            Assert.IsFalse(LexBuilder.CanSkipMarkupCompile(paths), "Editing a .xaml file must re-run WPF markup compilation.");
            File.SetLastWriteTimeUtc(xamlFile, t1);

            File.SetLastWriteTimeUtc(iconFile, t2.AddMinutes(1));
            Assert.IsFalse(LexBuilder.CanSkipMarkupCompile(paths), "Editing a Resource file must re-run WPF markup compilation.");
            File.SetLastWriteTimeUtc(iconFile, t1);

            File.SetLastWriteTimeUtc(projPath, t2.AddMinutes(1));
            Assert.IsFalse(LexBuilder.CanSkipMarkupCompile(paths), "Editing the .csproj file must re-run WPF markup compilation.");
            File.SetLastWriteTimeUtc(projPath, t1);

            File.Delete(gCsFile);
            Assert.IsFalse(LexBuilder.CanSkipMarkupCompile(paths), "Missing generated .g.cs file must re-run WPF markup compilation.");
            File.WriteAllText(gCsFile, "// restored");
            Assert.IsTrue(LexBuilder.CanSkipMarkupCompile(paths), "Restored markup state should allow skipping markup compilation again.");

            File.SetLastWriteTimeUtc(coreSrc, t2.AddMinutes(1));
            Assert.IsFalse(LexBuilder.AreDependencyProjectsUpToDate(paths), "Editing a dependency source file must rebuild project references.");
            File.SetLastWriteTimeUtc(coreSrc, t1);

            // A stale x64 dependency intermediate DLL older than its own source file must invalidate the fast path
            // even if LegendaryExplorer.dll itself is newer than the dependency source file.
            string coreX64IntermediateDir = Path.Combine(coreDir, "obj", "x64", "Debug", "net10.0");
            string coreX64IntermediateDll = Path.Combine(coreX64IntermediateDir, "LegendaryExplorerCore.dll");
            Directory.CreateDirectory(coreX64IntermediateDir);
            File.WriteAllText(coreX64IntermediateDll, "stale-dll");
            File.SetLastWriteTimeUtc(coreX64IntermediateDll, t1.AddMinutes(-5));
            Assert.IsFalse(LexBuilder.AreDependencyProjectsUpToDate(paths), "A stale x64 dependency DLL older than its source must rebuild project references.");
            File.SetLastWriteTimeUtc(coreX64IntermediateDll, t2);
            Assert.IsTrue(LexBuilder.AreDependencyProjectsUpToDate(paths), "Up-to-date x64 dependency DLL should allow fast path.");

            // Older reference assemblies (ref/ and refint/) are expected after implementation-only edits because MSBuild
            // skips rewriting ref\<Assembly>.dll when public metadata does not change; they must not force dependency rebuilds.
            string coreRefDll = Path.Combine(coreX64IntermediateDir, "ref", "LegendaryExplorerCore.dll");
            string coreRefIntDll = Path.Combine(coreX64IntermediateDir, "refint", "LegendaryExplorerCore.dll");
            Directory.CreateDirectory(Path.GetDirectoryName(coreRefDll)!);
            Directory.CreateDirectory(Path.GetDirectoryName(coreRefIntDll)!);
            File.WriteAllText(coreRefDll, "old-ref-dll");
            File.WriteAllText(coreRefIntDll, "old-refint-dll");
            File.SetLastWriteTimeUtc(coreRefDll, t1.AddMinutes(-10));
            File.SetLastWriteTimeUtc(coreRefIntDll, t1.AddMinutes(-10));
            Assert.IsTrue(LexBuilder.AreDependencyProjectsUpToDate(paths), "Older reference assemblies under ref/ or refint/ must not invalidate an up-to-date implementation DLL.");

            // Conversely, newer reference assemblies must not mask a stale implementation DLL.
            File.SetLastWriteTimeUtc(coreRefDll, t2);
            File.SetLastWriteTimeUtc(coreRefIntDll, t2);
            File.SetLastWriteTimeUtc(coreX64IntermediateDll, t1.AddMinutes(-5));
            Assert.IsFalse(LexBuilder.AreDependencyProjectsUpToDate(paths), "Newer ref/refint DLLs must not mask a stale implementation DLL.");
            File.SetLastWriteTimeUtc(coreX64IntermediateDll, t2);
            Assert.IsTrue(LexBuilder.AreDependencyProjectsUpToDate(paths), "Restored up-to-date implementation DLL should allow fast path again.");

            // AnyCPU projects (per .sln ActiveCfg) must inspect obj\<Config>, ignoring stale obj\x64\<Config> artifacts
            // or unbuilt secondary TFMs while still catching a stale active AnyCPU DLL.
            string wwiserAnyCpuDll = Path.Combine(wwiserDir, "obj", "Debug", "net8.0", "ME3Tweaks.Wwiser.dll");
            string wwiserSecondaryTfmDll = Path.Combine(wwiserDir, "obj", "Debug", "net462", "ME3Tweaks.Wwiser.dll");
            string wwiserStaleX64Dll = Path.Combine(wwiserDir, "obj", "x64", "Debug", "net8.0", "ME3Tweaks.Wwiser.dll");
            Directory.CreateDirectory(Path.GetDirectoryName(wwiserAnyCpuDll)!);
            Directory.CreateDirectory(Path.GetDirectoryName(wwiserSecondaryTfmDll)!);
            Directory.CreateDirectory(Path.GetDirectoryName(wwiserStaleX64Dll)!);
            File.WriteAllText(wwiserAnyCpuDll, "fresh-anycpu");
            File.WriteAllText(wwiserSecondaryTfmDll, "old-net462");
            File.WriteAllText(wwiserStaleX64Dll, "stale-x64");
            File.SetLastWriteTimeUtc(wwiserAnyCpuDll, t2);
            File.SetLastWriteTimeUtc(wwiserSecondaryTfmDll, t1.AddHours(-1));
            File.SetLastWriteTimeUtc(wwiserStaleX64Dll, t1.AddHours(-1));
            Assert.IsTrue(LexBuilder.AreDependencyProjectsUpToDate(paths), "Stale x64 or secondary-TFM DLLs must not invalidate an up-to-date AnyCPU dependency.");
            File.SetLastWriteTimeUtc(wwiserAnyCpuDll, t1.AddMinutes(-5));
            Assert.IsFalse(LexBuilder.AreDependencyProjectsUpToDate(paths), "A stale AnyCPU dependency DLL must rebuild project references.");
            File.SetLastWriteTimeUtc(wwiserAnyCpuDll, t2);
            Assert.IsTrue(LexBuilder.AreDependencyProjectsUpToDate(paths), "Restored up-to-date AnyCPU DLL should allow fast path again.");

            File.SetLastWriteTimeUtc(texSrc, oldNativeTime.AddMinutes(1));
            Assert.IsFalse(LexBuilder.AreDependencyProjectsUpToDate(paths), "Editing a native C++ source file must rebuild project references.");

            string sdkDir = Path.Combine(tempRoot, "sdk");
            Directory.CreateDirectory(Path.Combine(sdkDir, "8.0.400"));
            Directory.CreateDirectory(Path.Combine(sdkDir, "10.0.100"));
            Directory.CreateDirectory(Path.Combine(sdkDir, "11.0.101"));
            Assert.AreEqual("11.0.101", LexBuilder.DetectSdkVersionFromDirectory(sdkDir, 10));
            Assert.IsNull(LexBuilder.DetectSdkVersionFromDirectory(sdkDir, 12));
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    private static void EnsureWpfResources()
    {
        typeof(Application).GetField("_resourceAssembly", BindingFlags.Static | BindingFlags.NonPublic)!
            .SetValue(null, typeof(SettingsWindow).Assembly);
        _ = Application.Current ?? new Application();
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Application.Current.Resources = (ResourceDictionary)Application.LoadComponent(
            new Uri("/LegendaryExplorer;component/AppResources.xaml", UriKind.Relative));
    }

    private static void FlushDispatcher() =>
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
}
