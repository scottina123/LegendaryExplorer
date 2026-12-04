using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace LegendaryExplorer.MainWindow.Development
{
    /// <summary>One entry of <c>git status</c>, shown as a selectable row in the Push to Beta changes list.</summary>
    public sealed class GitChange : Misc.NotifyPropertyChangedBase
    {
        public GitChange(char indexStatus, char workTreeStatus, string path, string originalPath)
        {
            IndexStatus = indexStatus;
            WorkTreeStatus = workTreeStatus;
            Path = path;
            OriginalPath = originalPath;
        }

        public char IndexStatus { get; }
        public char WorkTreeStatus { get; }
        /// <summary>Repository-relative path, forward slashes.</summary>
        public string Path { get; }
        /// <summary>The path before a rename or copy, else null.</summary>
        public string OriginalPath { get; }

        public bool IsUntracked => IndexStatus == '?';
        public bool IsConflicted => IndexStatus == 'U' || WorkTreeStatus == 'U' || (IndexStatus == 'A' && WorkTreeStatus == 'A') || (IndexStatus == 'D' && WorkTreeStatus == 'D');
        /// <summary>git lists a repository nested in the working tree (e.g. a worktree) as one untracked directory. Adding it would commit a gitlink.</summary>
        public bool IsNestedRepository => IsUntracked && Path.EndsWith('/');
        public bool IsSelectable => !IsNestedRepository && !IsConflicted;

        private bool _isSelected;
        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (SetProperty(ref _isSelected, value && IsSelectable)) SelectionChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        internal event EventHandler SelectionChanged;

        /// <summary>Visual Studio style one-letter status.</summary>
        public string StatusLetter => IsConflicted ? "!" : IsUntracked ? "A" : (IndexStatus is 'R' or 'C' ? IndexStatus : (WorkTreeStatus != ' ' ? WorkTreeStatus : IndexStatus)).ToString();

        public string StatusDescription => IsConflicted ? "Conflicted" : IsNestedRepository ? "Nested Git repository (not committed)" : StatusLetter switch
        {
            "A" => IsUntracked ? "New (untracked)" : "Added",
            "M" => "Modified",
            "D" => "Deleted",
            "R" => "Renamed",
            "C" => "Copied",
            "T" => "Type changed",
            _ => "Changed"
        };

        public string ToolTip => OriginalPath == null ? $"{StatusDescription}: {Path}" : $"{StatusDescription}: {OriginalPath} -> {Path}";
    }

    internal sealed record GitRepositoryState(
        string Root,
        string Branch,
        string OriginUrl,
        string GitHubOwner,
        string GitHubRepository,
        string OperationInProgress,
        int? Ahead,
        int? Behind,
        bool OriginIsMirror,
        string PushUrl)
    {
        public bool IsGitHub => GitHubOwner != null;
        public string GitHubSlug => IsGitHub ? $"{GitHubOwner}/{GitHubRepository}" : null;
        public bool OriginIsHttps => PushUrl?.StartsWith("https://", StringComparison.OrdinalIgnoreCase) == true;

        /// <summary>origin's push URL (remote.origin.pushurl can differ from its fetch URL) must be the same GitHub repository.</summary>
        public bool PushUrlMatchesOrigin
        {
            get
            {
                GitClient.ParseGitHubRemote(PushUrl, out var owner, out var repo);
                return IsGitHub && string.Equals(owner, GitHubOwner, StringComparison.OrdinalIgnoreCase)
                                && string.Equals(repo, GitHubRepository, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    /// <summary>
    /// Thin async wrapper over git.exe for one repository. Uses the user's own git, config and credential helper (Git Credential Manager);
    /// it never reads, stores or passes credentials itself.
    /// </summary>
    internal sealed class GitClient
    {
        /// <summary>The only branch Push to Beta pushes (compared case-insensitively against the local branch, then used with its exact name).</summary>
        public const string BetaBranchName = "Beta";

        public string GitExecutable { get; }
        public string Root { get; }

        private GitClient(string gitExecutable, string root)
        {
            GitExecutable = gitExecutable;
            Root = root;
        }

        public static string FindGit()
        {
            var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var localPrograms = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs");
            return DevProcess.FindExecutable("git.exe",
                Path.Combine(programFiles, "Git", "cmd", "git.exe"),
                Path.Combine(localPrograms, "Git", "cmd", "git.exe"));
        }

        public static GitClient Create(string gitExecutable, string root) => new(gitExecutable, root);

        /// <summary>True if <paramref name="directory"/> is the root of a LEX source checkout (a git work tree containing the LEX solution).</summary>
        public static bool IsLexRepositoryRoot(string directory)
        {
            if (string.IsNullOrWhiteSpace(directory)) return false;
            try
            {
                var gitPath = Path.Combine(directory, ".git");
                return (Directory.Exists(gitPath) || File.Exists(gitPath))
                    && File.Exists(Path.Combine(directory, "LegendaryExplorer", "LegendaryExplorer.sln"));
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Walks up from <paramref name="start"/> to the first LEX source checkout root, or null.</summary>
        public static string FindLexRepositoryRoot(string start)
        {
            if (string.IsNullOrWhiteSpace(start)) return null;
            try
            {
                for (var dir = new DirectoryInfo(Path.GetFullPath(start)); dir != null; dir = dir.Parent)
                {
                    if (IsLexRepositoryRoot(dir.FullName)) return dir.FullName;
                }
            }
            catch
            {
                // Invalid path
            }
            return null;
        }

        // Every command runs without terminal prompts (LEX has no console). Read-only queries also forbid Git Credential Manager's
        // windows and don't take optional index locks, so a refresh never pops up a sign-in or blocks Visual Studio.
        private static readonly Dictionary<string, string> QuietEnvironment = new()
        {
            ["GIT_TERMINAL_PROMPT"] = "0",
            ["GCM_INTERACTIVE"] = "never",
            ["GIT_OPTIONAL_LOCKS"] = "0",
        };

        // Commands that may need to sign in to GitHub: Git Credential Manager may show its own sign-in window.
        private static readonly Dictionary<string, string> InteractiveEnvironment = new()
        {
            ["GIT_TERMINAL_PROMPT"] = "0",
        };

        public Task<DevProcessResult> RunAsync(params string[] args) => RunAsync(args, interactive: false);

        public Task<DevProcessResult> RunAsync(IEnumerable<string> args, bool interactive, string standardInput = null, Action<string> onOutputLine = null) =>
            DevProcess.RunAsync(GitExecutable, args, Root, interactive ? InteractiveEnvironment : QuietEnvironment, standardInput, onOutputLine);

        public async Task<string> GetOutputAsync(params string[] args)
        {
            var result = await RunAsync(args).ConfigureAwait(false);
            return result.Success ? result.StdOut.Trim() : null;
        }

        public async Task<GitRepositoryState> GetStateAsync()
        {
            var branchTask = GetOutputAsync("symbolic-ref", "--short", "-q", "HEAD");
            var originTask = GetOutputAsync("remote", "get-url", "origin");
            var gitDirTask = GetOutputAsync("rev-parse", "--absolute-git-dir");
            var mirrorTask = GetOutputAsync("config", "--bool", "remote.origin.mirror");
            var pushUrlTask = GetOutputAsync("remote", "get-url", "--push", "origin");
            await Task.WhenAll(branchTask, originTask, gitDirTask, mirrorTask, pushUrlTask).ConfigureAwait(false);

            string branch = branchTask.Result;
            string origin = originTask.Result;
            ParseGitHubRemote(origin, out var owner, out var repo);

            string operation = null;
            if (gitDirTask.Result is { } gitDir)
            {
                if (File.Exists(Path.Combine(gitDir, "MERGE_HEAD"))) operation = "a merge";
                else if (Directory.Exists(Path.Combine(gitDir, "rebase-merge")) || Directory.Exists(Path.Combine(gitDir, "rebase-apply"))) operation = "a rebase";
                else if (File.Exists(Path.Combine(gitDir, "CHERRY_PICK_HEAD"))) operation = "a cherry-pick";
                else if (File.Exists(Path.Combine(gitDir, "REVERT_HEAD"))) operation = "a revert";
                else if (File.Exists(Path.Combine(gitDir, "BISECT_LOG"))) operation = "a bisect";
            }

            int? ahead = null, behind = null;
            if (branch != null && await GetOutputAsync("rev-list", "--left-right", "--count", $"refs/remotes/origin/{branch}...HEAD").ConfigureAwait(false) is { } counts)
            {
                var parts = counts.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 2 && int.TryParse(parts[0], out var b) && int.TryParse(parts[1], out var a))
                {
                    behind = b;
                    ahead = a;
                }
            }

            return new GitRepositoryState(Root, branch, origin, owner, repo, operation, ahead, behind, mirrorTask.Result == "true", pushUrlTask.Result);
        }

        private static readonly Regex GitHubRemoteRegex = new(@"^(?:https://(?:[^@/]+@)?github\.com/|git@github\.com:|ssh://git@github\.com/)(?<owner>[^/]+)/(?<repo>[^/]+?)(?:\.git)?/?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static void ParseGitHubRemote(string url, out string owner, out string repository)
        {
            owner = repository = null;
            if (url == null) return;
            var m = GitHubRemoteRegex.Match(url.Trim());
            if (!m.Success) return;
            owner = m.Groups["owner"].Value;
            repository = m.Groups["repo"].Value;
        }

        /// <summary>Lists working tree changes, honouring .gitignore, as Visual Studio's Git Changes window does.</summary>
        public async Task<List<GitChange>> GetChangesAsync()
        {
            var result = await RunAsync("status", "--porcelain=v1", "-z", "--untracked-files=all").ConfigureAwait(false);
            if (!result.Success) throw new InvalidOperationException($"git status failed: {result.ErrorSummary}");
            return ParsePorcelainZ(result.StdOut);
        }

        internal static List<GitChange> ParsePorcelainZ(string output)
        {
            var changes = new List<GitChange>();
            var fields = output.Split('\0');
            for (int i = 0; i < fields.Length; i++)
            {
                var field = fields[i];
                if (field.Length < 4) continue;
                char x = field[0], y = field[1];
                var path = field[3..];
                string original = null;
                // Renames and copies are followed by the source path as a separate field
                if ((x is 'R' or 'C') && i + 1 < fields.Length)
                {
                    original = fields[++i];
                }
                changes.Add(new GitChange(x, y, path, original));
            }
            return changes.OrderBy(c => c.Path, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>
        /// Commits exactly <paramref name="changes"/>: stages them (including deletions and new files), then commits only those paths, so
        /// anything else already staged stays staged and uncommitted. Returns the failed result, or null on success.
        /// </summary>
        public async Task<DevProcessResult> CommitSelectedAsync(IReadOnlyCollection<GitChange> changes, string message, Action<string> log)
        {
            // Stage paths with working tree changes. A path whose change is only in the index (a staged deletion or rename source) has
            // nothing to add and would make 'git add' fail, but it still belongs in the commit's pathspec.
            var toAdd = changes.Where(c => c.WorkTreeStatus != ' ').Select(c => c.Path).Distinct().ToList();
            if (toAdd.Count > 0)
            {
                var add = await RunAsync(new[] { "add", "-A", "--pathspec-from-file=-", "--pathspec-file-nul" }, false, JoinNul(toAdd), log).ConfigureAwait(false);
                if (!add.Success) return add;
            }

            // An added-then-deleted file is now in neither the index nor HEAD; it has nothing to commit and would fail the pathspec.
            var toCommit = changes.Where(c => !(c.IndexStatus == 'A' && c.WorkTreeStatus == 'D'))
                .SelectMany(c => c.OriginalPath == null ? new[] { c.Path } : new[] { c.Path, c.OriginalPath })
                .Distinct().ToList();

            var messageFile = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"LEX_COMMIT_{Guid.NewGuid():N}.txt");
            try
            {
                await File.WriteAllTextAsync(messageFile, message, new System.Text.UTF8Encoding(false)).ConfigureAwait(false);
                var commit = await RunAsync(new[] { "commit", "--file", messageFile, "--cleanup=whitespace", "--pathspec-from-file=-", "--pathspec-file-nul" },
                    false, JoinNul(toCommit), log).ConfigureAwait(false);
                return commit.Success ? null : commit;
            }
            finally
            {
                try { File.Delete(messageFile); } catch { /* temp file */ }
            }
        }

        private static string JoinNul(IEnumerable<string> paths) => string.Join('\0', paths) + '\0';

        /// <summary>Unified diff of a change against the last commit (staged and unstaged together), like Visual Studio's Compare with Unmodified.</summary>
        public async Task<string> GetDiffAgainstHeadAsync(GitChange change)
        {
            string[] args = change.IsUntracked
                // A new file: show it all as added
                ? new[] { "diff", "--no-color", "--no-ext-diff", "--no-index", "--", "/dev/null", change.Path }
                : change.OriginalPath != null
                    ? new[] { "diff", "--no-color", "--no-ext-diff", "-M", "HEAD", "--", change.OriginalPath, change.Path }
                    : new[] { "diff", "--no-color", "--no-ext-diff", "HEAD", "--", change.Path };
            var result = await RunAsync(args).ConfigureAwait(false);
            // --no-index exits with 1 when the files differ
            if (!result.Success && !(change.IsUntracked && result.ExitCode == 1))
            {
                throw new InvalidOperationException(result.ErrorSummary);
            }
            return result.StdOut;
        }

        /// <summary>
        /// Puts changes back to the last commit, like Visual Studio's Undo Changes. Files that are new since the last commit are unstaged and
        /// returned for the caller to send to the Recycle Bin rather than deleted here.
        /// </summary>
        public async Task<(DevProcessResult failure, List<string> newFiles)> UndoChangesAsync(IReadOnlyCollection<GitChange> changes)
        {
            var newFiles = new List<string>();
            var restore = new List<string>();
            var unstage = new List<string>();
            foreach (var change in changes.Where(c => !c.IsNestedRepository))
            {
                if (change.IsUntracked)
                {
                    newFiles.Add(change.Path);
                }
                else if (change.IndexStatus is 'A' or 'C' || change.IndexStatus == 'R')
                {
                    // Not in HEAD: unstage it and recycle the file. A rename also brings its old path back.
                    unstage.Add(change.Path);
                    newFiles.Add(change.Path);
                    if (change.IndexStatus == 'R' && change.OriginalPath != null) restore.Add(change.OriginalPath);
                }
                else
                {
                    restore.Add(change.Path);
                }
            }

            if (unstage.Count > 0)
            {
                var rm = await RunAsync(new[] { "rm", "--cached", "-q", "-r", "--ignore-unmatch", "--pathspec-from-file=-", "--pathspec-file-nul" }, false, JoinNul(unstage)).ConfigureAwait(false);
                if (!rm.Success) return (rm, newFiles);
            }
            if (restore.Count > 0)
            {
                var result = await RunAsync(new[] { "restore", "--source=HEAD", "--staged", "--worktree", "--pathspec-from-file=-", "--pathspec-file-nul" }, false, JoinNul(restore)).ConfigureAwait(false);
                if (!result.Success) return (result, newFiles);
            }
            return (null, newFiles.Where(p => !p.EndsWith('/')).ToList());
        }

        /// <summary>Adds a pattern to the repository's root .gitignore (creating it if needed), unless it is already there.</summary>
        public async Task AddToGitIgnoreAsync(string pattern)
        {
            var file = System.IO.Path.Combine(Root, ".gitignore");
            var existing = File.Exists(file) ? await File.ReadAllTextAsync(file).ConfigureAwait(false) : "";
            if (existing.Split('\n').Any(l => l.TrimEnd('\r') == pattern)) return;
            var newline = existing.Contains("\r\n") ? "\r\n" : "\n";
            var prefix = existing.Length > 0 && !existing.EndsWith('\n') ? newline : "";
            await File.AppendAllTextAsync(file, prefix + pattern + newline).ConfigureAwait(false);
        }

        /// <summary>A .gitignore pattern matching exactly one repository path (special characters escaped, anchored to the root).</summary>
        public static string IgnorePatternForPath(string repositoryPath)
        {
            var escaped = Regex.Replace(repositoryPath.TrimEnd('/'), @"([\\*?\[\]!# ])", @"\$1");
            return "/" + escaped + (repositoryPath.EndsWith('/') ? "/" : "");
        }

        #region Git Credential Manager

        /// <summary>The GitHub accounts Git Credential Manager has stored, or null if GCM isn't available. Never shows UI.</summary>
        public async Task<List<string>> ListGitHubAccountsAsync()
        {
            var result = await RunAsync("credential-manager", "github", "list").ConfigureAwait(false);
            if (!result.Success) return null;
            return result.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        }

        /// <summary>Signs in to GitHub through Git Credential Manager's own window (browser or device flow). GCM stores the result in Windows Credential Manager.</summary>
        public Task<DevProcessResult> LoginGitHubAsync() =>
            RunAsync(new[] { "credential-manager", "github", "login" }, interactive: true);

        public Task<DevProcessResult> LogoutGitHubAsync(string account) =>
            RunAsync(new[] { "credential-manager", "github", "logout", account }, interactive: false);

        #endregion
    }
}
