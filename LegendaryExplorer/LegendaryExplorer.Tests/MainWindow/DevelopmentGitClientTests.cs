using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LegendaryExplorer.MainWindow.Development;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.MainWindow;

/// <summary>
/// Settings > Development's git operations, run against throwaway repositories (nothing here touches a network remote).
/// </summary>
[TestClass]
public class DevelopmentGitClientTests
{
    private string _root;
    private GitClient _git;

    [TestInitialize]
    public async Task CreateRepository()
    {
        var gitExe = GitClient.FindGit();
        if (gitExe == null) Assert.Inconclusive("git is not installed");
        _root = Path.Combine(Path.GetTempPath(), "LEXDevGit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_root, "LegendaryExplorer"));
        File.WriteAllText(Path.Combine(_root, "LegendaryExplorer", "LegendaryExplorer.sln"), "");
        _git = GitClient.Create(gitExe, _root);
        await Git("init", "-q", "-b", "Beta");
        await Git("config", "user.name", "LEX Test");
        await Git("config", "user.email", "lex@test.invalid");
        await Git("config", "core.autocrlf", "false");
        foreach (var name in new[] { "keep.txt", "modify.txt", "delete.txt", "rename.txt", "staged.txt" })
        {
            File.WriteAllText(Path.Combine(_root, name), name);
        }
        File.WriteAllText(Path.Combine(_root, ".gitignore"), "ignored.log\n");
        await Git("add", "-A");
        await Git("commit", "-q", "-m", "initial");
    }

    [TestCleanup]
    public void DeleteRepository()
    {
        if (_root == null || !Directory.Exists(_root)) return;
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal); // git marks objects read-only
        }
        Directory.Delete(_root, true);
    }

    private async Task<string> Git(params string[] args)
    {
        var result = await _git.RunAsync(args);
        Assert.IsTrue(result.Success, $"git {string.Join(" ", args)} failed: {result.ErrorSummary}");
        return result.StdOut;
    }

    [TestMethod]
    public void FindsTheRepositoryRootFromAnyFolderInside()
    {
        var nested = Directory.CreateDirectory(Path.Combine(_root, "LegendaryExplorer", "LegendaryExplorer", "bin", "x64", "WinDebug")).FullName;
        Assert.AreEqual(Path.GetFullPath(_root), GitClient.FindLexRepositoryRoot(nested));
        Assert.IsNull(GitClient.FindLexRepositoryRoot(Path.GetTempPath()));
    }

    [TestMethod]
    public async Task CommitsOnlyTheSelectedChanges()
    {
        File.AppendAllText(Path.Combine(_root, "modify.txt"), " changed");
        File.Delete(Path.Combine(_root, "delete.txt"));
        await Git("mv", "rename.txt", "renamed.txt");
        File.AppendAllText(Path.Combine(_root, "staged.txt"), " staged but not selected");
        await Git("add", "staged.txt");
        File.WriteAllText(Path.Combine(_root, "new.txt"), "new");
        File.WriteAllText(Path.Combine(_root, "untracked-unselected.txt"), "scratch");
        File.WriteAllText(Path.Combine(_root, "ignored.log"), "ignored");

        var changes = await _git.GetChangesAsync();
        CollectionAssert.AreEquivalent(
            new[] { "delete.txt", "modify.txt", "new.txt", "renamed.txt", "staged.txt", "untracked-unselected.txt" },
            changes.Select(c => c.Path).ToArray(), ".gitignore'd files must not be listed");
        var rename = changes.Single(c => c.Path == "renamed.txt");
        Assert.AreEqual("rename.txt", rename.OriginalPath);
        Assert.AreEqual("R", rename.StatusLetter);
        Assert.IsTrue(changes.Single(c => c.Path == "new.txt").IsUntracked);

        var selected = changes.Where(c => c.Path is "modify.txt" or "delete.txt" or "renamed.txt" or "new.txt").ToList();
        var failure = await _git.CommitSelectedAsync(selected, "# Selected changes\n\nBody line", _ => { });
        Assert.IsNull(failure, failure?.ErrorSummary);

        var committed = (await Git("show", "--name-status", "--format=%B", "HEAD")).Replace("\r", "");
        StringAssert.StartsWith(committed, "# Selected changes\n\nBody line", "Lines starting with # must be kept in the message");
        StringAssert.Contains(committed, "M\tmodify.txt");
        StringAssert.Contains(committed, "D\tdelete.txt");
        StringAssert.Contains(committed, "A\tnew.txt");
        StringAssert.Contains(committed, "renamed.txt");
        Assert.IsFalse(committed.Contains("staged.txt"), "An unselected staged change must not be committed");

        var remaining = await _git.GetChangesAsync();
        CollectionAssert.AreEquivalent(new[] { "staged.txt", "untracked-unselected.txt" }, remaining.Select(c => c.Path).ToArray());
        Assert.AreEqual('M', remaining.Single(c => c.Path == "staged.txt").IndexStatus, "The unselected staged change must stay staged");
    }

    [TestMethod]
    public async Task CommitsAStagedDeletionAndAStagedRenameWithNoWorkingTreeChange()
    {
        await Git("rm", "-q", "delete.txt");
        await Git("mv", "rename.txt", "renamed.txt");
        var changes = await _git.GetChangesAsync();
        var failure = await _git.CommitSelectedAsync(changes, "Staged only", _ => { });
        Assert.IsNull(failure, failure?.ErrorSummary);
        Assert.AreEqual(0, (await _git.GetChangesAsync()).Count);
    }

    [TestMethod]
    public async Task NestedRepositoriesCannotBeSelected()
    {
        var nested = Path.Combine(_root, "nested");
        Directory.CreateDirectory(nested);
        await DevProcess.RunAsync(_git.GitExecutable, new[] { "init", "-q" }, nested);
        File.WriteAllText(Path.Combine(nested, "file.txt"), "x");
        var change = (await _git.GetChangesAsync()).Single(c => c.Path.StartsWith("nested", StringComparison.Ordinal));
        Assert.IsTrue(change.IsNestedRepository);
        change.IsSelected = true;
        Assert.IsFalse(change.IsSelected, "Selecting a nested repository would commit a gitlink");
    }

    [TestMethod]
    public async Task ReportsBranchRemoteAndAheadBehind()
    {
        await Git("remote", "add", "origin", "https://github.com/someone/LegendaryExplorer.git");
        await Git("update-ref", "refs/remotes/origin/Beta", "HEAD");
        File.WriteAllText(Path.Combine(_root, "local.txt"), "local");
        await Git("add", "local.txt");
        await Git("commit", "-q", "-m", "local");

        var state = await _git.GetStateAsync();
        Assert.AreEqual("Beta", state.Branch);
        Assert.AreEqual("someone/LegendaryExplorer", state.GitHubSlug);
        Assert.IsTrue(state.PushUrlMatchesOrigin);
        Assert.AreEqual(1, state.Ahead);
        Assert.AreEqual(0, state.Behind);
        Assert.IsNull(state.OperationInProgress);

        await Git("remote", "set-url", "--push", "origin", "https://github.com/someone-else/LegendaryExplorer.git");
        Assert.IsFalse((await _git.GetStateAsync()).PushUrlMatchesOrigin, "A push URL to another repository must be caught");
    }

    [TestMethod]
    [DataRow("https://github.com/scottina123/LegendaryExplorer.git", "scottina123", "LegendaryExplorer")]
    [DataRow("https://github.com/ME3Tweaks/LegendaryExplorer", "ME3Tweaks", "LegendaryExplorer")]
    [DataRow("https://user@github.com/a/b.git/", "a", "b")]
    [DataRow("git@github.com:a/b.git", "a", "b")]
    [DataRow("ssh://git@github.com/a/b.git", "a", "b")]
    [DataRow("https://gitlab.com/a/b.git", null, null)]
    [DataRow("C:/repos/b.git", null, null)]
    public void ParsesGitHubRemotes(string url, string owner, string repo)
    {
        GitClient.ParseGitHubRemote(url, out var parsedOwner, out var parsedRepo);
        Assert.AreEqual(owner, parsedOwner);
        Assert.AreEqual(repo, parsedRepo);
    }

    [TestMethod]
    public void ChangesTreeCompactsSingleFolderChainsAndTracksTicks()
    {
        // The same layout as Visual Studio's Git Changes screenshot of this feature
        GitChange Modified(string path) => new(' ', 'M', path, null);
        var changes = new List<GitChange>
        {
            new('?', '?', "LegendaryExplorer/LegendaryExplorer/MainWindow/Development/DevelopmentPanel.xaml", null),
            new('?', '?', "LegendaryExplorer/LegendaryExplorer/MainWindow/Development/GitClient.cs", null),
            Modified("LegendaryExplorer/LegendaryExplorer/MainWindow/SettingsWindow.tt"),
            Modified("LegendaryExplorer/LegendaryExplorer/Misc/AppSettings/SettingsBuilder.cs"),
            Modified("LegendaryExplorer/LegendaryExplorer/LegendaryExplorer.csproj"),
            new('?', '?', "LegendaryExplorer/LegendaryExplorer.Tests/MainWindow/DevelopmentGitClientTests.cs", null),
            new('?', '?', ".claude/worktrees/agent-1/", null),
        };
        foreach (var c in changes) c.IsSelected = !c.IsUntracked;

        var tree = new ChangesTree();
        tree.Build(@"C:\repo", changes);
        string Row(ChangeTreeNode n) => new string(' ', n.Depth * 2) + n.Name;
        CollectionAssert.AreEqual(new[]
        {
            @"C:\repo",
            @"  .claude\worktrees",
            @"    agent-1/",
            @"  LegendaryExplorer",
            @"    LegendaryExplorer",
            @"      MainWindow",
            @"        Development",
            @"          DevelopmentPanel.xaml",
            @"          GitClient.cs",
            @"        SettingsWindow.tt",
            @"      Misc\AppSettings",
            @"        SettingsBuilder.cs",
            @"      LegendaryExplorer.csproj",
            @"    LegendaryExplorer.Tests\MainWindow",
            @"      DevelopmentGitClientTests.cs",
        }, tree.Rows.Select(Row).ToArray());

        var root = tree.Root;
        var development = tree.Rows.Single(r => r.Name == "Development");
        Assert.IsNull(root.IsChecked, "Some files are ticked");
        Assert.AreEqual(false, development.IsChecked);
        Assert.IsFalse(tree.Rows.Single(r => r.Name == "agent-1/").IsCheckable, "Nested repositories can't be ticked");
        Assert.IsFalse(tree.Rows.Single(r => r.Name == @".claude\worktrees").IsCheckable);

        development.IsChecked = true;
        Assert.IsTrue(changes.Where(c => c.Path.Contains("/Development/")).All(c => c.IsSelected));
        root.IsChecked = true;
        Assert.AreEqual(true, root.IsChecked, "Ticking the repository ticks every selectable file");
        Assert.IsFalse(changes.Single(c => c.IsNestedRepository).IsSelected);
        changes[2].IsSelected = false;
        Assert.IsNull(tree.Rows.Single(r => r.Name == "MainWindow").IsChecked, "Unticking a file updates its folders");
        Assert.IsNull(root.IsChecked);

        var mainWindow = tree.Rows.Single(r => r.Name == "MainWindow");
        mainWindow.IsExpanded = false;
        Assert.IsFalse(tree.Rows.Any(r => r.Name == "GitClient.cs" || r.Name == "SettingsWindow.tt"), "Collapsing hides the folder's rows");
        Assert.AreEqual(@"Misc\AppSettings", tree.Rows[tree.Rows.IndexOf(mainWindow) + 1].Name);
        tree.Build(@"C:\repo", changes);
        Assert.IsFalse(tree.Rows.Single(r => r.Name == "MainWindow").IsExpanded, "Collapsed folders stay collapsed across refreshes");
        tree.Rows.Single(r => r.Name == "MainWindow").IsExpanded = true;
        Assert.AreEqual(15, tree.Rows.Count);
    }

    [TestMethod]
    public async Task UndoChangesRestoresTrackedFilesAndHandsBackNewOnes()
    {
        File.WriteAllText(Path.Combine(_root, "modify.txt"), "edited");
        File.Delete(Path.Combine(_root, "delete.txt"));
        await Git("mv", "rename.txt", "renamed.txt");
        File.WriteAllText(Path.Combine(_root, "added.txt"), "added");
        await Git("add", "added.txt");
        File.WriteAllText(Path.Combine(_root, "untracked.txt"), "untracked");

        var (failure, newFiles) = await _git.UndoChangesAsync(await _git.GetChangesAsync());
        Assert.IsNull(failure, failure?.ErrorSummary);
        CollectionAssert.AreEquivalent(new[] { "added.txt", "renamed.txt", "untracked.txt" }, newFiles, "New files are returned to be recycled, not deleted");
        Assert.AreEqual("modify.txt", File.ReadAllText(Path.Combine(_root, "modify.txt")));
        Assert.IsTrue(File.Exists(Path.Combine(_root, "delete.txt")));
        Assert.IsTrue(File.Exists(Path.Combine(_root, "rename.txt")));
        Assert.IsTrue(File.Exists(Path.Combine(_root, "added.txt")), "UndoChangesAsync itself never deletes a file");
        var remaining = await _git.GetChangesAsync();
        Assert.IsTrue(remaining.All(c => c.IsUntracked), "Only the new files remain, now untracked");
    }

    [TestMethod]
    public async Task IgnoreAddsAnAnchoredPatternOnce()
    {
        File.WriteAllText(Path.Combine(_root, "scratch [1].log"), "x");
        var pattern = GitClient.IgnorePatternForPath("scratch [1].log");
        Assert.AreEqual(@"/scratch\ \[1\].log", pattern);
        await _git.AddToGitIgnoreAsync(pattern);
        await _git.AddToGitIgnoreAsync(pattern);
        Assert.AreEqual(1, File.ReadAllLines(Path.Combine(_root, ".gitignore")).Count(l => l == pattern));
        Assert.IsFalse((await _git.GetChangesAsync()).Any(c => c.Path.StartsWith("scratch", StringComparison.Ordinal)), "The escaped pattern must match the file");
    }

    [TestMethod]
    public async Task DiffShowsTrackedAndNewFiles()
    {
        File.WriteAllText(Path.Combine(_root, "modify.txt"), "edited");
        File.WriteAllText(Path.Combine(_root, "brand-new.txt"), "hello");
        var changes = await _git.GetChangesAsync();
        StringAssert.Contains(await _git.GetDiffAgainstHeadAsync(changes.Single(c => c.Path == "modify.txt")), "+edited");
        StringAssert.Contains(await _git.GetDiffAgainstHeadAsync(changes.Single(c => c.Path == "brand-new.txt")), "+hello");
    }

    [TestMethod]
    public void BuildCommandUsesTheSolutionTargetAndOnlyRedirectsLexWhenStaged()
    {
        var paths = LexBuilder.GetPaths(@"C:\src\LEX", "Debug", "net10.0-windows");
        Assert.AreEqual(@"C:\src\LEX\LegendaryExplorer\LegendaryExplorer\bin\x64\WinDebug\net10.0-windows\", paths.OutputDirectory);
        Assert.AreEqual(@"C:\src\LEX\LegendaryExplorer\LegendaryExplorer\bin\x64\LexStaged\Debug\net10.0-windows\", paths.StagingDirectory);

        var vs = new LexToolchain(@"C:\VS\MSBuild.exe", @"C:\dotnet\dotnet.exe", "10.0.401", "net10.0-windows", null);
        var (exe, args) = LexBuilder.GetBuildCommand(vs, paths, staged: false, restore: false, buildProjectReferences: false);
        Assert.AreEqual(@"C:\VS\MSBuild.exe", exe);
        CollectionAssert.IsSubsetOf(new[] { "-p:Configuration=Debug", "-p:Platform=x64", "-p:EmitAssetsLogMessages=false", "-p:BuildProjectReferences=false" }, args);
        Assert.IsFalse(args.Contains("-restore"), "Incremental builds must skip restore when assets are present.");
        Assert.IsFalse(args.Contains("-nodeReuse:false"), "Node reuse should stay enabled to match Visual Studio build speed.");
        Assert.IsFalse(args.Any(a => a.Contains("LexStagedOutputPath")));

        (_, args) = LexBuilder.GetBuildCommand(vs, paths, staged: false, restore: true, buildProjectReferences: true);
        CollectionAssert.IsSubsetOf(new[] { paths.Solution, "-t:LegendaryExplorer", "-restore", "-p:EmitAssetsLogMessages=false" }, args);
        Assert.IsFalse(args.Contains("-p:BuildProjectReferences=false"), "Full dependency builds must not skip project references.");

        var dotnetOnly = vs with { MSBuild = null };
        (exe, args) = LexBuilder.GetBuildCommand(dotnetOnly, paths, staged: true, restore: false);
        Assert.AreEqual(@"C:\dotnet\dotnet.exe", exe);
        CollectionAssert.IsSubsetOf(new[] { "build", paths.Project, "--no-restore", $"-p:LexStagedOutputPath={paths.StagingOutputPath}" }, args);
    }
}
