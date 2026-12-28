using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using LegendaryExplorer.Misc;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.Startup;
using MessageBox = LegendaryExplorer.SharedUI.ThemedMessageBox;

namespace LegendaryExplorer.MainWindow.Development
{
    public enum DevLogKind { Normal, Command, Warning, Error, Success }

    public sealed record DevLogLine(string Text, DevLogKind Kind);

    /// <summary>
    /// State and operations behind Settings > Development: Build LEX and Push to Beta. A single instance lives for the whole session so
    /// an operation keeps running (and its log is kept) when the Settings window is closed and reopened. Nothing here runs at startup:
    /// the tab initializes it the first time it is shown.
    /// </summary>
    public sealed class DevelopmentService : NotifyPropertyChangedBase
    {
        private static DevelopmentService _instance;
        public static DevelopmentService Instance => _instance ??= new DevelopmentService();

        private const int MaxLogLines = 5000;
        private readonly Dispatcher _dispatcher = Application.Current.Dispatcher;
        private GitClient _git;
        private string _gitExecutable;
        private LexToolchain _toolchain;
        private bool _initialized;

        private DevelopmentService()
        {
            BuildCommand = new GenericCommand(() => _ = BuildAsync(), () => !IsBuilding && RepositoryRoot != null);
            PushCommand = new GenericCommand(() => _ = PushToBetaAsync(), () => !IsPushing && !IsAccountBusy && _git != null);
            ConnectCommand = new GenericCommand(() => _ = ConnectAsync(), () => !IsAccountBusy && !IsPushing && _git != null && IsCredentialManagerAvailable);
            DisconnectCommand = new GenericCommand(() => _ = DisconnectAsync(), () => !IsAccountBusy && !IsPushing && ConnectedAccount != null);
            RefreshCommand = new GenericCommand(() => _ = RefreshAsync(), () => !IsPushing && !IsRefreshing);
            ClearLogCommand = new GenericCommand(() => Log.Clear(), () => Log.Count > 0);
            CopyLogCommand = new GenericCommand(() => Clipboard.SetText(string.Join(Environment.NewLine, Log.Select(l => l.Text))), () => Log.Count > 0);
            UseChangelogCommand = new GenericCommand(() => FillFromChangelog(_matchingEntries, _matchingChangelogText), () => _matchingChangelogText != null && !IsPushing);
            _buildTimer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => UpdateBuildStatus(), _dispatcher);
            _buildTimer.Stop();
            ChangesTree.CheckedChanged += OnSelectionChanged;
        }

        public ICommand BuildCommand { get; }
        public ICommand PushCommand { get; }
        public ICommand ConnectCommand { get; }
        public ICommand DisconnectCommand { get; }
        public ICommand RefreshCommand { get; }
        public ICommand ClearLogCommand { get; }
        public ICommand CopyLogCommand { get; }
        public ICommand UseChangelogCommand { get; }

        #region Repository

        public string RepositoryPathSetting
        {
            get => Settings.Development_RepositoryPath;
            set
            {
                value = value?.Trim() ?? "";
                if (value == Settings.Development_RepositoryPath) return;
                Settings.Development_RepositoryPath = value;
                OnPropertyChanged();
                DevShellIntegration.Refresh();
                if (_initialized) _ = RefreshAsync();
            }
        }

        private string _detectedRepositoryPath;
        /// <summary>The checkout this LEX was built from, found by walking up from its own folder.</summary>
        public string DetectedRepositoryPath
        {
            get => _detectedRepositoryPath;
            private set
            {
                if (SetProperty(ref _detectedRepositoryPath, value)) OnPropertyChanged(nameof(RepositoryPathWatermark));
            }
        }

        public string RepositoryPathWatermark => DetectedRepositoryPath != null
            ? $"Auto-detected: {DetectedRepositoryPath}"
            : "Not detected: browse to your LegendaryExplorer clone";

        private string _repositoryRoot;
        public string RepositoryRoot { get => _repositoryRoot; private set => SetProperty(ref _repositoryRoot, value); }

        private string _repositoryStatus = "Open this tab to load the repository.";
        public string RepositoryStatus { get => _repositoryStatus; private set => SetProperty(ref _repositoryStatus, value); }

        private bool _repositoryHasProblem;
        public bool RepositoryHasProblem { get => _repositoryHasProblem; private set => SetProperty(ref _repositoryHasProblem, value); }

        private GitRepositoryState _state;

        #endregion

        #region GitHub account

        public ObservableCollection<string> Accounts { get; } = new();

        private bool _isCredentialManagerAvailable = true;
        public bool IsCredentialManagerAvailable { get => _isCredentialManagerAvailable; private set => SetProperty(ref _isCredentialManagerAvailable, value); }

        private string _connectedAccount;
        /// <summary>The GitHub account pushes authenticate as. Selecting another known account switches to it.</summary>
        public string ConnectedAccount
        {
            get => _connectedAccount;
            set
            {
                if (!SetProperty(ref _connectedAccount, value)) return;
                if (value != null) Settings.Development_GitHubAccount = value;
                OnPropertyChanged(nameof(IsConnected));
                OnPropertyChanged(nameof(ConnectButtonText));
                OnPropertyChanged(nameof(AccountStatus));
            }
        }

        public bool IsConnected => ConnectedAccount != null;
        public string ConnectButtonText => IsConnected ? "Add account..." : "Connect GitHub...";

        private string _accountStatus;
        public string AccountStatus
        {
            get => _accountStatus ?? (IsConnected
                ? $"Signed in through Git Credential Manager{(_state?.GitHubSlug is { } slug ? $" · {slug}" : "")}"
                : IsCredentialManagerAvailable ? "Not connected. Connect signs in through Git Credential Manager, which keeps the credential in Windows Credential Manager." : null);
            private set => SetProperty(ref _accountStatus, value);
        }

        private bool _isAccountBusy;
        public bool IsAccountBusy { get => _isAccountBusy; private set => SetProperty(ref _isAccountBusy, value); }

        #endregion

        #region Changes

        public ObservableCollection<GitChange> Changes { get; } = new();

        private bool _isRefreshing;
        public bool IsRefreshing { get => _isRefreshing; private set => SetProperty(ref _isRefreshing, value); }

        /// <summary>The changes shown as a Visual Studio style tree; its rows are what the list displays.</summary>
        public ChangesTree ChangesTree { get; } = new();

        public int SelectedCount => Changes.Count(c => c.IsSelected);
        public string ChangesHeader => Changes.Count == 0 ? "Changes (0)" : $"Changes ({Changes.Count}) · {SelectedCount} ticked to commit";

        private void OnSelectionChanged(object sender, EventArgs e)
        {
            OnPropertyChanged(nameof(SelectedCount));
            OnPropertyChanged(nameof(ChangesHeader));
            ApplyMatchingChangelog();
        }

        private string _commitMessage = "";
        public string CommitMessage
        {
            get => _commitMessage;
            set
            {
                if (!SetProperty(ref _commitMessage, value)) return;
                // Emptying the box lets go of the changelog: a push then leaves PENDING_CHANGELOG.md alone
                if (string.IsNullOrWhiteSpace(value) && _filledFromChangelog != null)
                {
                    _filledFromChangelog = _filledMessage = null;
                    UpdateChangelogStatus();
                }
            }
        }

        #endregion

        #region Pending changelog

        private string _changelogRoot;                            // repository whose PENDING_CHANGELOG.md was read last
        private string _changelogRawText;                         // raw file text as last read, or null when missing/empty
        private IReadOnlyList<ChangelogEntry> _changelogEntries = Array.Empty<ChangelogEntry>();
        private IReadOnlyList<ChangelogEntry> _matchingEntries = Array.Empty<ChangelogEntry>();
        private string _matchingChangelogText;                    // markdown of entries matching the currently ticked files
        private int _matchingChangedCount;                        // count of entries matching any currently changed file (ticked or unticked)
        private string _filledFromChangelog;                      // the matching entries markdown the commit message was filled in from
        private string _filledMessage;                            // the message as filled in, to tell whether it was edited since

        private string _changelogStatus;
        /// <summary>Under the commit message: where it came from, or that agents have logged changes it doesn't use.</summary>
        public string ChangelogStatus { get => _changelogStatus; private set => SetProperty(ref _changelogStatus, value); }

        private bool _canUseChangelog;
        public bool CanUseChangelog { get => _canUseChangelog; private set => SetProperty(ref _canUseChangelog, value); }

        private static IEnumerable<string> GetChangePaths(IEnumerable<GitChange> changes)
        {
            foreach (var change in changes)
            {
                if (!string.IsNullOrEmpty(change.Path)) yield return change.Path;
                if (!string.IsNullOrEmpty(change.OriginalPath)) yield return change.OriginalPath;
            }
        }

        /// <summary>
        /// Reads PENDING_CHANGELOG.md, which coding agents add to as they work (AGENTS.md), and applies only entries matching
        /// the currently ticked changes unless the message was typed or edited by hand; then it only offers them.
        /// </summary>
        private void LoadPendingChangelog()
        {
            var root = RepositoryRoot;
            WatchChangelog(root);
            var text = root == null ? null : PendingChangelog.ReadText(root);
            if (root != _changelogRoot || text != _changelogRawText)
            {
                _changelogRoot = root;
                _changelogRawText = text;
                _changelogEntries = text == null ? Array.Empty<ChangelogEntry>() : PendingChangelog.Parse(text);
            }
            ApplyMatchingChangelog();
        }

        private void ApplyMatchingChangelog()
        {
            var matchingSelected = PendingChangelog.FilterForPaths(_changelogEntries, GetChangePaths(Changes.Where(c => c.IsSelected)));
            var matchingChanged = PendingChangelog.FilterForPaths(_changelogEntries, GetChangePaths(Changes));
            var matchingText = PendingChangelog.FormatEntries(matchingSelected);

            bool changed = matchingText != _matchingChangelogText || matchingChanged.Count != _matchingChangedCount;
            _matchingEntries = matchingSelected;
            _matchingChangelogText = matchingText;
            _matchingChangedCount = matchingChanged.Count;

            bool untouched = string.IsNullOrWhiteSpace(CommitMessage) || CommitMessage == _filledMessage;
            if (untouched)
            {
                if (matchingText != null)
                {
                    if (_filledFromChangelog != matchingText) FillFromChangelog(matchingSelected, matchingText);
                }
                else if (_filledFromChangelog != null)
                {
                    CommitMessage = ""; // no ticked changes match any pending changelog entry
                }
            }

            UpdateChangelogStatus();
            if (changed) CommandManager.InvalidateRequerySuggested();
        }

        private FileSystemWatcher _changelogWatcher;
        private DispatcherTimer _changelogDebounce;

        /// <summary>Picks up entries agents add while the tab is open; watches only that one file.</summary>
        private void WatchChangelog(string root)
        {
            if (_changelogWatcher?.Path == root) return;
            _changelogWatcher?.Dispose();
            _changelogWatcher = null;
            if (root == null || !Directory.Exists(root)) return;
            _changelogDebounce ??= new DispatcherTimer(TimeSpan.FromMilliseconds(400), DispatcherPriority.Background, (_, _) =>
            {
                _changelogDebounce.Stop();
                if (!IsPushing && !IsRefreshing) _ = OnChangelogFileChangedAsync();
            }, _dispatcher);
            _changelogDebounce.Stop();
            try
            {
                _changelogWatcher = new FileSystemWatcher(root, PendingChangelog.FileName)
                {
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                    IncludeSubdirectories = false,
                };
                FileSystemEventHandler changed = (_, _) => _dispatcher.BeginInvoke(() => { _changelogDebounce.Stop(); _changelogDebounce.Start(); });
                _changelogWatcher.Changed += changed;
                _changelogWatcher.Created += changed;
                _changelogWatcher.Deleted += changed;
                _changelogWatcher.Renamed += (_, _) => changed(null, null);
                _changelogWatcher.EnableRaisingEvents = true;
            }
            catch (Exception ex)
            {
                _changelogWatcher?.Dispose();
                _changelogWatcher = null;
                AppendLog($"Not watching {PendingChangelog.FileName} for changes ({ex.Message}); Refresh picks them up.", DevLogKind.Warning);
            }
        }

        private async Task OnChangelogFileChangedAsync()
        {
            if (IsPushing || IsRefreshing) return;
            try
            {
                if (_git != null) SetChanges(await _git.GetChangesAsync());
            }
            catch
            {
                // Keep the existing changes list if git status is momentarily busy
            }
            LoadPendingChangelog();
        }

        private void FillFromChangelog(IReadOnlyList<ChangelogEntry> entries, string matchingText)
        {
            if (matchingText == null || entries == null || entries.Count == 0) return;
            _filledFromChangelog = matchingText;
            _filledMessage = PendingChangelog.ComposeCommitMessage(entries);
            CommitMessage = _filledMessage;
            UpdateChangelogStatus();
        }

        private void UpdateChangelogStatus()
        {
            int matchingSelected = _matchingEntries.Count;
            string changes(int n) => $"{n} change{(n == 1 ? "" : "s")}";
            if (matchingSelected > 0 && _filledFromChangelog != null && _filledFromChangelog == _matchingChangelogText)
            {
                ChangelogStatus = $"Filled in from {PendingChangelog.FileName} ({changes(matchingSelected)} matching ticked files).";
                CanUseChangelog = false;
            }
            else if (matchingSelected > 0)
            {
                ChangelogStatus = _filledFromChangelog != null
                    ? $"Ticked changes now match {changes(matchingSelected)} in {PendingChangelog.FileName}."
                    : $"{PendingChangelog.FileName} has {changes(matchingSelected)} matching ticked files.";
                CanUseChangelog = true;
            }
            else if (_matchingChangedCount > 0)
            {
                ChangelogStatus = $"{PendingChangelog.FileName} has {changes(_matchingChangedCount)} for unticked files.";
                CanUseChangelog = false;
            }
            else
            {
                ChangelogStatus = null;
                CanUseChangelog = false;
            }
        }

        /// <summary>
        /// After a push commits changes, removes the committed entries and prunes any stale entries whose files are no longer changed.
        /// </summary>
        private void RemoveCommittedChangelogEntries(IReadOnlyCollection<GitChange> remainingChanges)
        {
            if (RepositoryRoot == null) return;
            try
            {
                int removed = PendingChangelog.RemoveCommittedAndStale(RepositoryRoot, _filledFromChangelog, GetChangePaths(remainingChanges));
                if (removed > 0)
                {
                    AppendLog($"Removed {removed} committed/stale {(removed == 1 ? "entry" : "entries")} from {PendingChangelog.FileName}.");
                }
            }
            catch (Exception ex)
            {
                AppendLog($"Could not update {PendingChangelog.FileName}: {ex.Message}. Remove the committed entries yourself.", DevLogKind.Warning);
            }
            _filledFromChangelog = _filledMessage = null;
            _changelogRoot = _changelogRawText = null; // read it again
            _changelogEntries = _matchingEntries = Array.Empty<ChangelogEntry>();
            _matchingChangelogText = null;
            _matchingChangedCount = 0;
        }

        #endregion

        #region Status

        public static IReadOnlyList<string> BuildConfigurations { get; } = new[] { "Debug", "Release" };

        public string BuildConfiguration
        {
            get => BuildConfigurations.Contains(Settings.Development_BuildConfiguration) ? Settings.Development_BuildConfiguration : "Debug";
            set
            {
                if (!BuildConfigurations.Contains(value) || value == Settings.Development_BuildConfiguration) return;
                Settings.Development_BuildConfiguration = value;
                OnPropertyChanged();
            }
        }

        private bool _isBuilding;
        public bool IsBuilding { get => _isBuilding; private set { if (SetProperty(ref _isBuilding, value)) CommandManager.InvalidateRequerySuggested(); } }

        private bool _isPushing;
        public bool IsPushing { get => _isPushing; private set { if (SetProperty(ref _isPushing, value)) CommandManager.InvalidateRequerySuggested(); } }

        private string _buildStatus = "";
        public string BuildStatus { get => _buildStatus; private set => SetProperty(ref _buildStatus, value); }

        private string _pushStatus = "";
        public string PushStatus { get => _pushStatus; private set => SetProperty(ref _pushStatus, value); }

        private string _lastCommitHash;
        public string LastCommitHash { get => _lastCommitHash; private set => SetProperty(ref _lastCommitHash, value); }

        private string _lastCommitUrl;
        public string LastCommitUrl { get => _lastCommitUrl; private set => SetProperty(ref _lastCommitUrl, value); }

        #endregion

        #region Log

        public ObservableCollection<DevLogLine> Log { get; } = new();
        /// <summary>Raised on the UI thread after lines are added, so the view can scroll to the end.</summary>
        public event EventHandler LogAppended;

        private readonly ConcurrentQueue<DevLogLine> _pendingLog = new();
        private int _logFlushScheduled;

        /// <summary>Thread-safe; lines from build and git output are batched onto the UI thread.</summary>
        public void AppendLog(string text, DevLogKind kind = DevLogKind.Normal)
        {
            if (text == null) return;
            foreach (var line in text.Replace("\r", "").Split('\n'))
            {
                if (line.Length > 0 || kind != DevLogKind.Normal) _pendingLog.Enqueue(new DevLogLine(line, kind));
            }
            if (Interlocked.Exchange(ref _logFlushScheduled, 1) == 0)
            {
                _dispatcher.BeginInvoke(FlushLog, DispatcherPriority.Background);
            }
        }

        private void FlushLog()
        {
            Interlocked.Exchange(ref _logFlushScheduled, 0);
            bool wasEmpty = Log.Count == 0;
            bool added = false;
            while (_pendingLog.TryDequeue(out var line))
            {
                Log.Add(line);
                added = true;
            }
            while (Log.Count > MaxLogLines) Log.RemoveAt(0);
            if (!added) return;
            if (wasEmpty) CommandManager.InvalidateRequerySuggested(); // enables Copy/Clear
            LogAppended?.Invoke(this, EventArgs.Empty);
        }

        private void LogGitFailure(string what, DevProcessResult result) =>
            AppendLog($"{what} failed: {result.ErrorSummary}", DevLogKind.Error);

        #endregion

        #region Initialization and refresh

        /// <summary>Called whenever the Development tab becomes visible. The first call finds git and the repository and loads the accounts.</summary>
        public async Task OnShownAsync()
        {
            if (IsBuilding) return;
            if (!_initialized)
            {
                _initialized = true;
                _gitExecutable = await Task.Run(GitClient.FindGit);
                DetectedRepositoryPath = await Task.Run(() => GitClient.FindLexRepositoryRoot(AppContext.BaseDirectory));
                await RefreshAsync(includeAccounts: true);
            }
            else if (!IsPushing && !IsRefreshing)
            {
                await RefreshAsync();
            }
        }

        private Task RefreshAsync() => RefreshAsync(includeAccounts: false);

        private async Task RefreshAsync(bool includeAccounts)
        {
            if (IsRefreshing) return;
            IsRefreshing = true;
            try
            {
                if (_gitExecutable == null)
                {
                    _git = null;
                    SetRepositoryProblem("Git for Windows was not found. Install it from https://git-scm.com (it includes Git Credential Manager).");
                    RepositoryRoot = ResolveRepositoryRoot();
                    return;
                }

                RepositoryRoot = ResolveRepositoryRoot();
                if (RepositoryRoot == null)
                {
                    _git = null;
                    SetRepositoryProblem(string.IsNullOrWhiteSpace(RepositoryPathSetting)
                        ? "This LEX was not built from a source checkout. Set the repository path to your LegendaryExplorer clone."
                        : $"'{RepositoryPathSetting}' is not a LegendaryExplorer git checkout (it needs .git and LegendaryExplorer\\LegendaryExplorer.sln).");
                    SetChanges(new List<GitChange>());
                    return;
                }

                _git = GitClient.Create(_gitExecutable, RepositoryRoot);
                if (includeAccounts || Accounts.Count == 0)
                {
                    await RefreshAccountsAsync();
                }

                _state = await _git.GetStateAsync();
                OnPropertyChanged(nameof(AccountStatus));
                UpdateRepositoryStatus();
                SetChanges(await _git.GetChangesAsync());
                LoadPendingChangelog();
            }
            catch (Exception ex)
            {
                SetRepositoryProblem(ex.Message);
            }
            finally
            {
                IsRefreshing = false;
                CommandManager.InvalidateRequerySuggested();
            }
        }

        private string ResolveRepositoryRoot() =>
            !string.IsNullOrWhiteSpace(RepositoryPathSetting)
                ? LexBuilder.ResolveRepositoryRoot(RepositoryPathSetting)
                : DetectedRepositoryPath;

        private string EnsureBuildRepositoryRoot()
        {
            if (RepositoryRoot != null) return RepositoryRoot;
            DetectedRepositoryPath ??= GitClient.FindLexRepositoryRoot(AppContext.BaseDirectory);
            RepositoryRoot = ResolveRepositoryRoot();
            CommandManager.InvalidateRequerySuggested();
            return RepositoryRoot;
        }

        private void SetRepositoryProblem(string message)
        {
            RepositoryStatus = message;
            RepositoryHasProblem = true;
        }

        private void UpdateRepositoryStatus()
        {
            var s = _state;
            var parts = new List<string>();
            string problem = null;
            if (s.Branch == null) problem = "HEAD is detached; check out Beta to push.";
            else if (!IsBetaBranch(s.Branch)) problem = $"On branch '{s.Branch}'. Push to Beta only pushes the Beta branch; check out Beta to push.";
            else if (s.OperationInProgress != null) problem = $"{char.ToUpper(s.OperationInProgress[0])}{s.OperationInProgress[1..]} is in progress; finish or abort it before pushing.";
            else if (!s.IsGitHub) problem = s.OriginUrl == null ? "The repository has no 'origin' remote." : $"origin ({s.OriginUrl}) is not a GitHub repository.";

            parts.Add(s.GitHubSlug ?? s.OriginUrl ?? "no origin");
            if (s.Branch != null) parts.Add($"branch {s.Branch}");
            if (s.Ahead is { } ahead && s.Behind is { } behind)
            {
                parts.Add(ahead == 0 && behind == 0 ? "up to date with origin" : $"{ahead} ahead, {behind} behind origin/{s.Branch} (as of the last fetch)");
            }
            RepositoryStatus = problem ?? $"{RepositoryRoot} · {string.Join(" · ", parts)}";
            RepositoryHasProblem = problem != null;
        }

        private static bool IsBetaBranch(string branch) => string.Equals(branch, GitClient.BetaBranchName, StringComparison.OrdinalIgnoreCase);

        private void SetChanges(List<GitChange> changes, bool selectNewTrackedChanges = true)
        {
            // Keep the user's selection for files still changed; new tracked changes start selected and new untracked files unselected,
            // so stray logs and scratch files are never committed by accident.
            var previous = Changes.ToDictionary(c => c.Path, c => c.IsSelected, StringComparer.Ordinal);
            Changes.Clear();
            foreach (var change in changes)
            {
                change.IsSelected = previous.TryGetValue(change.Path, out var wasSelected) ? wasSelected : selectNewTrackedChanges && !change.IsUntracked;
                Changes.Add(change);
            }
            ChangesTree.Build(RepositoryRoot, Changes);
            OnSelectionChanged(null, EventArgs.Empty);
        }

        #endregion

        #region Accounts

        private async Task RefreshAccountsAsync()
        {
            if (_git == null) return;
            var accounts = await _git.ListGitHubAccountsAsync();
            IsCredentialManagerAvailable = accounts != null;
            Accounts.Clear();
            if (accounts == null)
            {
                ConnectedAccount = null;
                AccountStatus = "Git Credential Manager was not found. Pushes use whatever credential helper git is configured with.";
                return;
            }
            AccountStatus = null;
            foreach (var account in accounts) Accounts.Add(account);
            var saved = Settings.Development_GitHubAccount;
            ConnectedAccount = accounts.FirstOrDefault(a => string.Equals(a, saved, StringComparison.OrdinalIgnoreCase)) ?? accounts.FirstOrDefault();
        }

        private async Task ConnectAsync()
        {
            if (_git == null) return;
            IsAccountBusy = true;
            try
            {
                var before = await _git.ListGitHubAccountsAsync() ?? new List<string>();
                AppendLog("Signing in to GitHub through Git Credential Manager...", DevLogKind.Command);
                var result = await _git.LoginGitHubAsync();
                if (!result.Success)
                {
                    LogGitFailure("GitHub sign-in", result);
                    return;
                }
                var after = await _git.ListGitHubAccountsAsync() ?? new List<string>();
                var account = after.Except(before, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
                if (account != null) Settings.Development_GitHubAccount = account;
                await RefreshAccountsAsync();
                AppendLog(ConnectedAccount != null ? $"Connected as {ConnectedAccount}." : "Sign-in finished, but Git Credential Manager lists no GitHub account.",
                    ConnectedAccount != null ? DevLogKind.Success : DevLogKind.Warning);
            }
            catch (Exception ex)
            {
                AppendLog($"GitHub sign-in failed: {ex.Message}", DevLogKind.Error);
            }
            finally
            {
                IsAccountBusy = false;
                CommandManager.InvalidateRequerySuggested();
            }
        }

        private async Task DisconnectAsync()
        {
            var account = ConnectedAccount;
            if (_git == null || account == null) return;
            if (ShowMessage($"Sign {account} out of Git Credential Manager?\n\nThis removes the stored GitHub credential for {account} from this PC, so git and Visual Studio will also ask to sign in again.",
                    "Disconnect GitHub", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
            {
                return;
            }

            IsAccountBusy = true;
            try
            {
                var result = await _git.LogoutGitHubAsync(account);
                if (result.Success)
                {
                    AppendLog($"Signed {account} out of GitHub.", DevLogKind.Success);
                    if (string.Equals(Settings.Development_GitHubAccount, account, StringComparison.OrdinalIgnoreCase)) Settings.Development_GitHubAccount = "";
                }
                else
                {
                    LogGitFailure("Disconnect", result);
                }
                _connectedAccount = null;
                await RefreshAccountsAsync();
                OnPropertyChanged(nameof(ConnectedAccount));
            }
            finally
            {
                IsAccountBusy = false;
                CommandManager.InvalidateRequerySuggested();
            }
        }

        #endregion

        #region Build

        private enum BuildCompletionMode
        {
            PromptOnStaged,
            AutoRelaunchRunningApp,
            AutoRelaunchStandalone
        }

        private readonly DispatcherTimer _buildTimer;
        private readonly Stopwatch _buildStopwatch = new();
        private int _buildErrors, _buildWarnings;
        private string _buildCurrentProject;
        private readonly HashSet<string> _seenDiagnostics = new();
        private bool _autoRelaunchCurrentBuild;

        /// <summary>
        /// Opens Settings > Development and runs a build that automatically installs/launches LEX when it succeeds.
        /// Used when "Rebuild LEX and Launch" is invoked while LEX is already running.
        /// </summary>
        public void TriggerRebuildAndLaunch()
        {
            SettingsWindow.ShowDevelopmentTab();
            if (IsBuilding)
            {
                _autoRelaunchCurrentBuild = true;
                return;
            }
            _ = BuildAsync(BuildCompletionMode.AutoRelaunchRunningApp);
        }

        /// <summary>
        /// Runs a build for the standalone Rebuild LEX window (when LEX was not already running) and launches the new build on success.
        /// </summary>
        public Task<bool> RebuildAndLaunchStandaloneAsync(CancellationToken cancellationToken, Action releaseSingleInstance) =>
            BuildAsync(BuildCompletionMode.AutoRelaunchStandalone, cancellationToken, releaseSingleInstance);

        private static readonly Regex ErrorRegex = new(@"(^|[\s:(])error( [A-Za-z]+\d+)?\s*:", RegexOptions.Compiled);
        private static readonly Regex WarningRegex = new(@"(^|[\s:(])warning( [A-Za-z]+\d+)?\s*:", RegexOptions.Compiled);
        private static readonly Regex ProjectBuiltRegex = new(@"^\s*([\w.\-]+) -> \S", RegexOptions.Compiled);
        // The post-build xcopy of Resources\exec lists every file it copies
        private static readonly Regex CopiedFileRegex = new(@"^\s*[A-Za-z]:\\.* -> [A-Za-z]:\\|^\s*\d+ File\(s\) copied", RegexOptions.Compiled);
        // WPF compiles a temporary project first, so each XAML-related diagnostic is reported for both; the trailing [project] differs
        private static readonly Regex DiagnosticProjectSuffixRegex = new(@"\s*\[[^\]]*\]\s*$", RegexOptions.Compiled);

        private bool IsNewDiagnostic(string line)
        {
            var key = DiagnosticProjectSuffixRegex.Replace(line.Trim(), "");
            lock (_seenDiagnostics) return _seenDiagnostics.Add(key);
        }

        private void UpdateBuildStatus()
        {
            var elapsed = _buildStopwatch.Elapsed;
            var counts = $"{_buildErrors} error{(_buildErrors == 1 ? "" : "s")}, {_buildWarnings} warning{(_buildWarnings == 1 ? "" : "s")}";
            BuildStatus = $"Building{(_buildCurrentProject != null ? $" (built {_buildCurrentProject})" : "")}... {counts} · {elapsed:mm\\:ss}";
        }

        private void OnBuildOutput(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            if (ErrorRegex.IsMatch(line))
            {
                if (!IsNewDiagnostic(line)) return;
                Interlocked.Increment(ref _buildErrors);
                AppendLog(line.Trim(), DevLogKind.Error);
            }
            else if (WarningRegex.IsMatch(line))
            {
                if (!IsNewDiagnostic(line)) return;
                Interlocked.Increment(ref _buildWarnings);
                AppendLog(line.Trim(), DevLogKind.Warning);
            }
            else if (!CopiedFileRegex.IsMatch(line))
            {
                if (ProjectBuiltRegex.Match(line) is { Success: true } m) _buildCurrentProject = m.Groups[1].Value;
                AppendLog(line.TrimEnd());
            }
        }

        private async Task<bool> BuildAsync(
            BuildCompletionMode mode = BuildCompletionMode.PromptOnStaged,
            CancellationToken cancellationToken = default,
            Action releaseSingleInstance = null)
        {
            if (IsBuilding) return false;
            var repoRoot = EnsureBuildRepositoryRoot();
            if (repoRoot == null)
            {
                BuildStatus = "Build failed: source repository not found.";
                AppendLog(string.IsNullOrWhiteSpace(RepositoryPathSetting)
                    ? "Build failed: this LEX was not built from a source checkout. Set the repository path in Settings > Development."
                    : $"Build failed: '{RepositoryPathSetting}' is not a LegendaryExplorer git checkout (it needs .git and LegendaryExplorer\\LegendaryExplorer.sln).",
                    DevLogKind.Error);
                return false;
            }

            IsBuilding = true;
            _autoRelaunchCurrentBuild = mode != BuildCompletionMode.PromptOnStaged;
            _buildErrors = _buildWarnings = 0;
            _buildCurrentProject = null;
            lock (_seenDiagnostics) _seenDiagnostics.Clear();
            _buildStopwatch.Restart();
            _buildTimer.Start();
            UpdateBuildStatus();
            var configuration = BuildConfiguration;
            try
            {
                AppendLog($"=== Build LEX ({configuration}|x64) ===", DevLogKind.Command);
                var project = LexBuilder.GetPaths(repoRoot, configuration, "").Project;
                var tfm = LexBuilder.ReadTargetFramework(project);
                var paths = LexBuilder.GetPaths(repoRoot, configuration, tfm);

                if (_toolchain == null || _toolchain.TargetFramework != tfm)
                {
                    BuildStatus = "Finding build tools...";
                    _toolchain = await LexBuilder.DetectToolchainAsync(tfm);
                }
                cancellationToken.ThrowIfCancellationRequested();
                AppendLog($"Using {_toolchain.Description}; .NET SDK {_toolchain.DotnetSdk}.");
                if (_toolchain.Notes != null) AppendLog(_toolchain.Notes, DevLogKind.Warning);

                // A running LEX (this one, usually) holds its output folder's files open. Building over them would fail part way and leave a
                // mix of old and new files, so build into a staging folder instead and install it once LEX has exited.
                var running = LexBuilder.GetProcessesRunningFrom(paths.OutputDirectory);
                bool staged = running.Count > 0;
                foreach (var p in running) p.Dispose();
                if (staged)
                {
                    LexBuilder.CancelPendingInstall(paths);
                    AppendLog($"LEX is running from {paths.OutputDirectory}, so this build goes to {paths.StagingDirectory} and is installed when LEX closes.");
                }

                bool needsRestore = LexBuilder.NeedsRestore(paths);
                bool buildProjectReferences = needsRestore || !LexBuilder.AreDependencyProjectsUpToDate(paths);
                bool skipMarkupCompile = !buildProjectReferences
                    && string.Equals(paths.Configuration, "Debug", StringComparison.OrdinalIgnoreCase)
                    && LexBuilder.CanSkipMarkupCompile(paths);
                var (exe, args) = LexBuilder.GetBuildCommand(_toolchain, paths, staged, needsRestore, buildProjectReferences, skipMarkupCompile);
                AppendLog($"> \"{exe}\" {string.Join(" ", args.Select(a => a.Contains(' ') ? $"\"{a}\"" : a))}", DevLogKind.Command);
                var result = await DevProcess.RunAsync(exe, args, Path.GetDirectoryName(paths.Solution), LexBuilder.GetBuildEnvironment(), null, OnBuildOutput, cancellationToken);
                if (!result.Success && (!needsRestore || !buildProjectReferences || skipMarkupCompile))
                {
                    bool missingRestore = !needsRestore && ContainsAnyDiagnostic(result, "NETSDK1004", "NETSDK1064", "NU1100");
                    bool retryFullBuild = !buildProjectReferences || skipMarkupCompile;
                    if (missingRestore || retryFullBuild)
                    {
                        AppendLog(missingRestore
                            ? "NuGet restore state was out of date; retrying full build with restore..."
                            : "Fast build failed; retrying full build with markup compilation and project references...",
                            DevLogKind.Warning);
                        _buildErrors = _buildWarnings = 0;
                        lock (_seenDiagnostics) _seenDiagnostics.Clear();
                        (exe, args) = LexBuilder.GetBuildCommand(_toolchain, paths, staged, restore: missingRestore || needsRestore, buildProjectReferences: true, skipMarkupCompile: false);
                        AppendLog($"> \"{exe}\" {string.Join(" ", args.Select(a => a.Contains(' ') ? $"\"{a}\"" : a))}", DevLogKind.Command);
                        result = await DevProcess.RunAsync(exe, args, Path.GetDirectoryName(paths.Solution), LexBuilder.GetBuildEnvironment(), null, OnBuildOutput, cancellationToken);
                    }
                }
                _buildStopwatch.Stop();
                var summary = $"{_buildErrors} error(s), {_buildWarnings} warning(s) in {_buildStopwatch.Elapsed:mm\\:ss}";

                if (!result.Success)
                {
                    BuildStatus = $"Build failed: {summary}";
                    AppendLog($"Build failed (exit code {result.ExitCode}): {summary}.{(staged ? " The installed LEX was not changed." : "")}", DevLogKind.Error);
                    return false;
                }

                var logFile = Path.Combine(Path.GetTempPath(), "LegendaryExplorer", "InstallStagedBuild.log");
                var builtExe = Path.Combine(paths.OutputDirectory, $"{LexBuilder.ProjectName}.exe");
                bool autoRelaunch = _autoRelaunchCurrentBuild || mode != BuildCompletionMode.PromptOnStaged;

                if (!staged)
                {
                    if (!autoRelaunch)
                    {
                        BuildStatus = $"Build succeeded: {summary}";
                        AppendLog($"Build succeeded: {summary}. Output: {paths.OutputDirectory}", DevLogKind.Success);
                        return true;
                    }

                    BuildStatus = $"Build succeeded: {summary}. Launching LEX...";
                    AppendLog($"Build succeeded: {summary}. Launching {builtExe}...", DevLogKind.Success);
                    if (mode == BuildCompletionMode.AutoRelaunchStandalone)
                    {
                        releaseSingleInstance?.Invoke();
                        Process.Start(new ProcessStartInfo(builtExe)
                        {
                            WorkingDirectory = Path.GetDirectoryName(builtExe) ?? paths.OutputDirectory,
                            UseShellExecute = true
                        });
                    }
                    else
                    {
                        LexBuilder.ScheduleRelaunchAfterExit(builtExe, logFile);
                        Application.Current.MainWindow?.Close();
                    }
                    return true;
                }

                LexBuilder.MarkStagingComplete(paths);
                BuildStatus = autoRelaunch
                    ? $"Build succeeded: {summary}. Installing and launching LEX..."
                    : $"Build succeeded: {summary}. Installs when LEX closes.";
                AppendLog($"Build succeeded: {summary}.", DevLogKind.Success);
                bool restart = autoRelaunch || ShowMessage("LEX built successfully.\n\nThis LEX is running from the build folder, so the new build was staged and is installed when LEX closes.\n\nRestart LEX now to install it?",
                    "Build LEX", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
                LexBuilder.ScheduleStagedInstall(paths, restart, logFile);
                AppendLog(restart ? "Restarting LEX to install the new build..." : $"The new build will be installed when LEX closes (log: {logFile}).");
                if (restart && mode != BuildCompletionMode.AutoRelaunchStandalone)
                {
                    // Closing the main window shuts LEX down normally (tools get their usual close prompts). The installer waits for the exit.
                    Application.Current.MainWindow?.Close();
                }
                return true;
            }
            catch (OperationCanceledException)
            {
                BuildStatus = "Build cancelled.";
                AppendLog("Build cancelled.", DevLogKind.Warning);
                return false;
            }
            catch (Exception ex)
            {
                BuildStatus = "Build failed";
                AppendLog($"Build failed: {ex.Message}", DevLogKind.Error);
                return false;
            }
            finally
            {
                _buildTimer.Stop();
                _buildStopwatch.Stop();
                _autoRelaunchCurrentBuild = false;
                IsBuilding = false;
            }
        }

        private static bool ContainsAnyDiagnostic(DevProcessResult result, params string[] codes)
        {
            foreach (var code in codes)
            {
                if (result.StdOut.Contains(code, StringComparison.OrdinalIgnoreCase)
                    || result.StdErr.Contains(code, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        #endregion

        #region Push to Beta

        /// <summary>
        /// Commits the selected changes and pushes local Beta to origin/Beta in one step. Only ever pushes Beta to origin, never forces,
        /// never switches branches and never discards anything. Remote commits are merged (after asking), never overwritten.
        /// </summary>
        private async Task PushToBetaAsync()
        {
            if (IsPushing || _git == null) return;
            IsPushing = true;
            PushStatus = "Checking the repository...";
            LastCommitHash = LastCommitUrl = null;
            try
            {
                AppendLog("=== Push to Beta ===", DevLogKind.Command);
                // Re-read the working tree so the commit matches it exactly: ticked files keep their tick, files that changed since the list
                // was shown are listed but not ticked (never committed unseen), and files that are no longer changed drop out.
                int shownSelected = Changes.Count(c => c.IsSelected);
                SetChanges(await _git.GetChangesAsync(), selectNewTrackedChanges: false);
                var selected = Changes.Where(c => c.IsSelected).ToList();
                if (selected.Count != shownSelected)
                {
                    AppendLog($"{shownSelected - selected.Count} ticked file(s) no longer have changes and were skipped.", DevLogKind.Warning);
                }
                var message = CommitMessage?.Trim() ?? "";

                // Validate everything before touching the repository
                var state = _state = await _git.GetStateAsync();
                UpdateRepositoryStatus();
                if (Fail(state.Branch == null, "HEAD is detached. Check out the Beta branch first; Push to Beta does not switch branches.")) return;
                if (Fail(!IsBetaBranch(state.Branch), $"The current branch is '{state.Branch}'. Push to Beta only pushes the Beta branch and does not switch branches; check out Beta first.")) return;
                if (Fail(state.OperationInProgress != null, $"{state.OperationInProgress} is in progress. Finish or abort it first.")) return;
                if (Fail(!state.IsGitHub, $"origin ({state.OriginUrl ?? "missing"}) is not a GitHub repository.")) return;
                if (Fail(!state.PushUrlMatchesOrigin, $"origin pushes to {state.PushUrl}, not {state.GitHubSlug}. Push to Beta only pushes to the repository origin fetches from.")) return;
                if (Fail(state.OriginIsMirror, "origin is configured as a mirror (remote.origin.mirror), which would push every branch. Push to Beta refuses to push to it.")) return;
                if (Fail(Changes.Any(c => c.IsConflicted), "The working tree has unresolved conflicts. Resolve them first.")) return;
                if (Fail(selected.Count > 0 && message.Length == 0, "Enter a commit message.")) return;

                var branch = state.Branch; // exact local name, e.g. Beta
                var remoteRef = $"refs/heads/{branch}";
                AppendLog($"Repository {state.GitHubSlug}, branch {branch}{(ConnectedAccount != null ? $", account {ConnectedAccount}" : "")}.");

                // The branch must already exist on origin under the same name: never create a new remote branch.
                PushStatus = "Contacting GitHub...";
                var lsRemote = await RunNetworkGitAsync("ls-remote", "--heads", "origin", remoteRef);
                if (!lsRemote.Success)
                {
                    Fail(true, DescribeNetworkFailure("Contacting origin", lsRemote));
                    return;
                }
                if (Fail(!lsRemote.StdOut.Split('\n').Any(l => l.TrimEnd().EndsWith("\t" + remoteRef, StringComparison.Ordinal)),
                        $"origin has no branch named exactly '{branch}'. Push to Beta only updates an existing Beta branch.")) return;

                PushStatus = "Fetching origin...";
                var fetch = await RunNetworkGitAsync("fetch", "--no-tags", "origin", $"+{remoteRef}:refs/remotes/origin/{branch}");
                if (!fetch.Success)
                {
                    Fail(true, DescribeNetworkFailure("Fetching origin", fetch));
                    return;
                }

                int behind = int.TryParse(await _git.GetOutputAsync("rev-list", "--count", $"HEAD..refs/remotes/origin/{branch}"), out var b) ? b : 0;
                int ahead = int.TryParse(await _git.GetOutputAsync("rev-list", "--count", $"refs/remotes/origin/{branch}..HEAD"), out var a) ? a : 0;
                if (Fail(selected.Count == 0 && ahead == 0, "Nothing to push: no changes are selected and local Beta has no commits that origin doesn't.")) return;

                if (behind > 0 && ShowMessage(
                        $"origin/{branch} has {behind} commit{(behind == 1 ? "" : "s")} that your local {branch} doesn't.\n\nMerge {(behind == 1 ? "it" : "them")} into your local {branch} and then push? " +
                        "Nothing on GitHub is overwritten.\n\nCancel stops here without committing anything.",
                        "Push to Beta", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
                {
                    PushStatus = "Cancelled; nothing was committed or pushed.";
                    AppendLog(PushStatus);
                    return;
                }

                if (selected.Count > 0)
                {
                    PushStatus = $"Committing {selected.Count} file{(selected.Count == 1 ? "" : "s")}...";
                    AppendLog($"Committing {selected.Count} selected file(s).");
                    var commitFailure = await _git.CommitSelectedAsync(selected, message, l => { if (!l.StartsWith("warning: in the working copy of", StringComparison.Ordinal)) AppendLog(l); });
                    if (commitFailure != null)
                    {
                        Fail(true, $"Commit failed: {commitFailure.ErrorSummary}\nNothing was pushed. The selected files may be staged; nothing was discarded.");
                        await RefreshChangesQuietlyAsync();
                        return;
                    }
                    ahead++;
                    // The commit exists now whatever happens to the push, so its message and changelog entries are used up
                    var remainingChanges = await _git.GetChangesAsync();
                    RemoveCommittedChangelogEntries(remainingChanges);
                    CommitMessage = "";
                }

                if (behind > 0)
                {
                    PushStatus = $"Merging origin/{branch}...";
                    var merge = await _git.RunAsync(new[] { "merge", "--no-edit", $"refs/remotes/origin/{branch}" }, false, null, l => AppendLog(l));
                    if (!merge.Success)
                    {
                        var conflicts = await _git.GetOutputAsync("diff", "--name-only", "--diff-filter=U");
                        if (!string.IsNullOrWhiteSpace(conflicts))
                        {
                            var abort = await _git.RunAsync("merge", "--abort");
                            Fail(true, $"Merging origin/{branch} conflicts in:\n{conflicts}\n" +
                                       (abort.Success ? "The merge was aborted, so your branch is as it was" : "The merge could not be aborted automatically; resolve it in git") +
                                       (selected.Count > 0 ? " (your new commit is kept locally)" : "") + ". Merge origin/Beta yourself, resolve the conflicts, then push again.");
                        }
                        else
                        {
                            Fail(true, $"Merging origin/{branch} failed: {merge.ErrorSummary}\nNothing was pushed{(selected.Count > 0 ? "; your new commit is kept locally" : "")}.");
                        }
                        await RefreshChangesQuietlyAsync();
                        return;
                    }
                }

                // Explicit refspec, never forced (no '+'), Beta only: no other branch, tags or submodules are pushed.
                PushStatus = "Pushing to GitHub...";
                AppendLog($"Pushing {branch} to origin/{branch}...");
                var push = await RunNetworkGitAsync(new[] { "push", "--porcelain", "--no-follow-tags", "--recurse-submodules=no", "origin", $"refs/heads/{branch}:{remoteRef}" },
                    l => AppendLog(l));
                if (!push.Success)
                {
                    Fail(true, DescribePushFailure(push, selected.Count > 0));
                    await RefreshChangesQuietlyAsync();
                    return;
                }

                var hash = await _git.GetOutputAsync("rev-parse", "HEAD");
                LastCommitHash = hash?[..Math.Min(hash.Length, 10)];
                LastCommitUrl = hash == null ? null : $"https://github.com/{state.GitHubOwner}/{state.GitHubRepository}/commit/{hash}";
                PushStatus = "Pushed to origin/" + branch + ":";
                AppendLog($"Pushed {hash} to origin/{branch}: {LastCommitUrl}", DevLogKind.Success);
                await RefreshChangesQuietlyAsync();
            }
            catch (Exception ex)
            {
                PushStatus = "Push failed.";
                AppendLog($"Push to Beta failed: {ex.Message}", DevLogKind.Error);
            }
            finally
            {
                IsPushing = false;
            }

            bool Fail(bool condition, string reason)
            {
                if (!condition) return false;
                PushStatus = reason.Split('\n')[0];
                AppendLog(reason, DevLogKind.Error);
                return true;
            }
        }

        /// <summary>Network git commands authenticate as the connected account and may show Git Credential Manager's sign-in window.</summary>
        private Task<DevProcessResult> RunNetworkGitAsync(params string[] args) => RunNetworkGitAsync(args, null);

        private Task<DevProcessResult> RunNetworkGitAsync(string[] args, Action<string> onLine)
        {
            var fullArgs = new List<string>();
            if (ConnectedAccount != null && _state?.OriginIsHttps == true)
            {
                fullArgs.Add("-c");
                fullArgs.Add($"credential.https://github.com.username={ConnectedAccount}");
            }
            fullArgs.AddRange(args);
            return _git.RunAsync(fullArgs, interactive: true, null, onLine);
        }

        private static bool IsAuthenticationFailure(string text) =>
            Regex.IsMatch(text, @"Authentication failed|could not read Username|could not read Password|terminal prompts disabled|Permission to .* denied|returned error: 403|HTTP 401|Invalid username or password|Repository not found",
                RegexOptions.IgnoreCase);

        private string DescribeNetworkFailure(string what, DevProcessResult result)
        {
            var output = result.StdErr + result.StdOut;
            if (IsAuthenticationFailure(output))
            {
                return $"{what} failed: GitHub did not accept the credentials{(ConnectedAccount != null ? $" for {ConnectedAccount}" : "")}. " +
                       "Use Connect GitHub (or pick another account) and try again. Nothing was pushed.";
            }
            return $"{what} failed: {result.ErrorSummary}\nNothing was pushed.";
        }

        private string DescribePushFailure(DevProcessResult push, bool committed)
        {
            var output = push.StdErr + push.StdOut;
            var kept = committed ? " Your commit is kept locally; press Push to Beta again to retry." : "";
            if (IsAuthenticationFailure(output))
            {
                return DescribeNetworkFailure("Push", push) + kept;
            }
            if (Regex.IsMatch(output, @"\[rejected\]|non-fast-forward|fetch first|\(stale info\)", RegexOptions.IgnoreCase))
            {
                return "GitHub rejected the push because origin/Beta changed in the meantime. Nothing was overwritten." + kept;
            }
            if (Regex.IsMatch(output, @"GH006|protected branch", RegexOptions.IgnoreCase))
            {
                return "GitHub rejected the push: Beta is a protected branch for this account." + kept;
            }
            return $"Push failed: {push.ErrorSummary}{kept}";
        }

        private async Task RefreshChangesQuietlyAsync()
        {
            try
            {
                _state = await _git.GetStateAsync();
                UpdateRepositoryStatus();
                SetChanges(await _git.GetChangesAsync());
                LoadPendingChangelog();
            }
            catch (Exception ex)
            {
                AppendLog($"Could not refresh the changes list: {ex.Message}", DevLogKind.Warning);
            }
        }

        #endregion

        #region Change actions (changes tree context menu)

        /// <summary>The changes tree can be acted on (not while a push is committing or merging).</summary>
        public bool CanModifyChanges => _git != null && !IsPushing;

        public async Task ShowDiffAsync(GitChange change)
        {
            if (_git == null || change == null || change.IsNestedRepository) return;
            try
            {
                var diff = await _git.GetDiffAgainstHeadAsync(change);
                var window = new DiffWindow(change.Path, string.IsNullOrWhiteSpace(diff) ? "No differences from the last commit (for example, only line endings or file mode changed)." : diff);
                var owner = Application.Current.Windows.OfType<SettingsWindow>().FirstOrDefault(w => w.IsVisible);
                if (owner != null) window.Owner = owner;
                window.Show();
            }
            catch (Exception ex)
            {
                AppendLog($"Could not compare {change.Path}: {ex.Message}", DevLogKind.Error);
            }
        }

        /// <summary>Visual Studio's Undo Changes, after confirmation. New files go to the Recycle Bin instead of being deleted.</summary>
        public async Task UndoChangesAsync(IReadOnlyList<GitChange> changes)
        {
            changes = changes.Where(c => !c.IsNestedRepository).Distinct().ToList();
            if (!CanModifyChanges || changes.Count == 0) return;
            int newCount = changes.Count(c => c.IsUntracked || c.IndexStatus is 'A' or 'C' or 'R');
            int resetCount = changes.Count - newCount;
            var what = changes.Count == 1 ? changes[0].Path : $"{changes.Count} files";
            var details = new List<string>();
            if (resetCount > 0) details.Add($"{resetCount} file{(resetCount == 1 ? " is" : "s are")} put back to the last commit. Those edits can't be recovered.");
            if (newCount > 0) details.Add($"{newCount} new file{(newCount == 1 ? " is" : "s are")} moved to the Recycle Bin.");
            if (ShowMessage($"Undo changes to {what}?\n\n{string.Join("\n", details)}", "Undo Changes", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK)
            {
                return;
            }

            try
            {
                var (failure, newFiles) = await _git.UndoChangesAsync(changes);
                foreach (var path in newFiles)
                {
                    var full = Path.Combine(RepositoryRoot, path.Replace('/', Path.DirectorySeparatorChar));
                    if (!File.Exists(full)) continue;
                    Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(full, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                        Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                }
                if (failure != null) LogGitFailure("Undo changes", failure);
                else AppendLog($"Undid changes to {what}.", DevLogKind.Success);
            }
            catch (Exception ex)
            {
                AppendLog($"Undo changes failed: {ex.Message}", DevLogKind.Error);
            }
            await RefreshChangesQuietlyAsync();
        }

        public async Task IgnoreAsync(IEnumerable<string> patterns)
        {
            if (!CanModifyChanges) return;
            try
            {
                foreach (var pattern in patterns.Distinct())
                {
                    await _git.AddToGitIgnoreAsync(pattern);
                    AppendLog($"Added '{pattern}' to .gitignore.");
                }
            }
            catch (Exception ex)
            {
                AppendLog($"Could not update .gitignore: {ex.Message}", DevLogKind.Error);
            }
            await RefreshChangesQuietlyAsync();
        }

        #endregion

        private static MessageBoxResult ShowMessage(string text, string caption, MessageBoxButton buttons, MessageBoxImage image)
        {
            var owner = Application.Current.Windows.OfType<SettingsWindow>().FirstOrDefault(w => w.IsVisible) ?? Application.Current.MainWindow;
            return owner != null && owner.IsVisible
                ? MessageBox.Show(owner, text, caption, buttons, image)
                : MessageBox.Show(text, caption, buttons, image);
        }
    }
}
