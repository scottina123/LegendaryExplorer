using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace LegendaryExplorer.MainWindow.Development
{
    /// <summary>One change described in PENDING_CHANGELOG.md: a summary line and optional detail lines.</summary>
    public sealed record ChangelogEntry(string Summary, IReadOnlyList<string> Details)
    {
        public string ToMarkdown()
        {
            var sb = new StringBuilder("- ").Append(Summary);
            foreach (var line in Details) sb.Append('\n').Append(line.Length == 0 ? "" : "  " + line);
            return sb.ToString();
        }
    }

    /// <summary>
    /// PENDING_CHANGELOG.md at the repository root: coding agents add an entry for every uncommitted change they make (see AGENTS.md),
    /// listing the changed files on a "Files:" line. Settings > Development filters entries to those matching currently changed/ticked files,
    /// fills the commit message in from them, and removes committed or stale entries on push. The file is gitignored.
    /// Format: one "- summary" line per change, with any detail lines indented under it.
    /// </summary>
    public static class PendingChangelog
    {
        public const string FileName = "PENDING_CHANGELOG.md";
        private const int MaxSubjectLength = 72;

        // Matches "File: ..." or "Files: ..." at the start of a detail line or after sentence/separator punctuation.
        private static readonly Regex FilesLabelRegex = new(@"(?:^|(?<=[\s.;:,(\[]))Files?:\s*(.*)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        // Expands shorthand like "PackageEditorWindow.xaml(.cs)" into "PackageEditorWindow.xaml" and "PackageEditorWindow.xaml.cs".
        private static readonly Regex ShorthandExtensionRegex = new(@"(?<base>[^\s,;()\[\]'""`]+)\(\.(?<ext>[A-Za-z0-9_]+)\)",
            RegexOptions.CultureInvariant);

        private static readonly Regex ProseFileTokenRegex = new(@"^(?:\.[A-Za-z0-9_-]+|.+[\\/].+|.+?\.[A-Za-z0-9]{1,8})$",
            RegexOptions.CultureInvariant);

        private static readonly Regex UppercaseExtensionlessFileRegex = new(@"^[A-Z][A-Z0-9_-]{1,}$",
            RegexOptions.CultureInvariant);

        public static string PathFor(string repositoryRoot) => Path.Combine(repositoryRoot, FileName);

        /// <summary>The file's text with \n line endings, or null when it is missing or has no entries.</summary>
        public static string ReadText(string repositoryRoot)
        {
            try
            {
                var path = PathFor(repositoryRoot);
                if (!File.Exists(path)) return null;
                var text = File.ReadAllText(path).Replace("\r\n", "\n");
                return Parse(text).Count == 0 ? null : text;
            }
            catch (IOException)
            {
                return null; // an agent is writing it right now: the next refresh picks it up
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
        }

        public static List<ChangelogEntry> Parse(string text)
        {
            var entries = new List<ChangelogEntry>();
            if (string.IsNullOrEmpty(text)) return entries;
            string summary = null;
            var details = new List<string>();
            foreach (var rawLine in text.Replace("\r\n", "\n").Split('\n'))
            {
                var line = rawLine.TrimEnd();
                if (line.StartsWith("- ") || line.StartsWith("* "))
                {
                    Flush();
                    summary = line[2..].Trim();
                }
                else if (summary != null)
                {
                    // Detail lines belong to the entry above; markdown headings and comments outside entries are ignored
                    details.Add(line.StartsWith("  ") ? line[2..] : line.TrimStart());
                }
            }
            Flush();
            return entries;

            void Flush()
            {
                if (summary != null)
                {
                    while (details.Count > 0 && details[^1].Length == 0) details.RemoveAt(details.Count - 1);
                    if (summary.Length > 0) entries.Add(new ChangelogEntry(summary, details.ToList()));
                }
                summary = null;
                details.Clear();
            }
        }

        /// <summary>
        /// Extracts normalized file paths referenced by an entry. Uses the explicit "Files:" / "File:" section when present,
        /// otherwise falls back to file paths/names mentioned in the entry text.
        /// </summary>
        public static IReadOnlyList<string> ExtractFiles(ChangelogEntry entry)
        {
            if (entry == null) return Array.Empty<string>();
            var results = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void AddPath(string raw)
            {
                var normalized = NormalizePath(raw);
                if (normalized.Length > 0 && seen.Add(normalized)) results.Add(normalized);
            }

            // Look for the last explicit File:/Files: section in the entry's details.
            int labelLine = -1;
            string labelTail = null;
            for (int i = entry.Details.Count - 1; i >= 0; i--)
            {
                var match = FilesLabelRegex.Match(entry.Details[i]);
                if (match.Success)
                {
                    labelLine = i;
                    labelTail = match.Groups[1].Value;
                    break;
                }
            }

            if (labelLine >= 0)
            {
                var block = new StringBuilder(labelTail);
                for (int i = labelLine + 1; i < entry.Details.Count; i++)
                {
                    if (string.IsNullOrWhiteSpace(entry.Details[i])) break;
                    block.Append('\n').Append(entry.Details[i]);
                }

                var expanded = ExpandShorthand(block.ToString());
                foreach (var segment in expanded.Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var cleaned = CleanToken(segment);
                    if (cleaned.Length == 0) continue;

                    if (cleaned.IndexOfAny(new[] { ' ', '\t' }) < 0)
                    {
                        if (IsFileLikeToken(cleaned, allowUppercaseExtensionless: true)) AddPath(cleaned);
                    }
                    else
                    {
                        var tokens = cleaned.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)
                            .Select(CleanToken)
                            .Where(t => IsFileLikeToken(t, allowUppercaseExtensionless: false))
                            .ToList();
                        if (tokens.Count > 1)
                        {
                            foreach (var t in tokens) AddPath(t);
                        }
                        else if (tokens.Count == 1)
                        {
                            // Could be prose around one filename or a single path containing spaces
                            if (cleaned.Contains('/') || cleaned.Contains('\\'))
                            {
                                AddPath(cleaned);
                            }
                            AddPath(tokens[0]);
                        }
                    }
                }
                return results;
            }

            // Fallback for older entries without a Files: line: extract file-like tokens from details and summary.
            var text = ExpandShorthand(string.Join("\n", entry.Details.Prepend(entry.Summary)));
            foreach (var rawToken in text.Split(new[] { ' ', '\t', '\r', '\n', ',', ';', '(', ')', '[', ']', '<', '>' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var cleaned = CleanToken(rawToken);
                if (IsFileLikeToken(cleaned, allowUppercaseExtensionless: false)) AddPath(cleaned);
            }
            return results;
        }

        private static string ExpandShorthand(string text) =>
            ShorthandExtensionRegex.Replace(text, m => $"{m.Groups["base"].Value}, {m.Groups["base"].Value}.{m.Groups["ext"].Value}");

        private static string CleanToken(string token)
        {
            if (string.IsNullOrWhiteSpace(token)) return "";
            var s = token.Trim();
            s = s.Trim('"', '\'', '`', '(', ')', '[', ']', '{', '}', '<', '>');
            s = s.TrimEnd('.', ',', ';', ':');
            s = s.Trim('"', '\'', '`');
            return s;
        }

        private static bool IsFileLikeToken(string token, bool allowUppercaseExtensionless)
        {
            if (string.IsNullOrWhiteSpace(token)) return false;
            if (token.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                token.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            if (ProseFileTokenRegex.IsMatch(token)) return true;
            return allowUppercaseExtensionless && UppercaseExtensionlessFileRegex.IsMatch(token);
        }

        internal static string NormalizePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            var normalized = path.Trim().Replace('\\', '/');
            while (normalized.StartsWith("./", StringComparison.Ordinal)) normalized = normalized[2..];
            normalized = normalized.TrimStart('/');
            return normalized;
        }

        /// <summary>
        /// True when an entry's path reference matches a repository-relative changed path (exact match or path-boundary suffix match).
        /// </summary>
        public static bool MatchesPath(string entryPath, string changedPath)
        {
            var entry = NormalizePath(entryPath);
            var changed = NormalizePath(changedPath);
            if (entry.Length == 0 || changed.Length == 0) return false;

            if (entry.EndsWith('/'))
            {
                if (entry.Length <= 1) return false;
                return changed.StartsWith(entry, StringComparison.OrdinalIgnoreCase)
                    || changed.Contains("/" + entry, StringComparison.OrdinalIgnoreCase);
            }

            return changed.Equals(entry, StringComparison.OrdinalIgnoreCase)
                || changed.EndsWith("/" + entry, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>True when at least one file referenced by <paramref name="entry"/> matches one of <paramref name="changedPaths"/>.</summary>
        public static bool MatchesAnyPath(ChangelogEntry entry, IReadOnlyCollection<string> changedPaths)
        {
            if (entry == null || changedPaths == null || changedPaths.Count == 0) return false;
            var files = ExtractFiles(entry);
            if (files.Count == 0) return false;
            foreach (var file in files)
            {
                foreach (var changed in changedPaths)
                {
                    if (MatchesPath(file, changed)) return true;
                }
            }
            return false;
        }

        /// <summary>Returns only the entries whose referenced files match at least one path in <paramref name="changedPaths"/>.</summary>
        public static List<ChangelogEntry> FilterForPaths(IEnumerable<ChangelogEntry> entries, IEnumerable<string> changedPaths)
        {
            if (entries == null || changedPaths == null) return new List<ChangelogEntry>();
            var normalized = changedPaths.Select(NormalizePath).Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (normalized.Count == 0) return new List<ChangelogEntry>();
            return entries.Where(e => MatchesAnyPath(e, normalized)).ToList();
        }

        /// <summary>Serializes a list of entries back into the normalized PENDING_CHANGELOG.md format.</summary>
        public static string FormatEntries(IReadOnlyList<ChangelogEntry> entries) =>
            entries == null || entries.Count == 0 ? null : string.Join("\n", entries.Select(e => e.ToMarkdown())) + "\n";

        /// <summary>
        /// A commit message for the entries. One entry: its summary as the subject, its details as the body.
        /// Several: a subject naming them (all of them when they fit in 72 characters), then every entry as a list.
        /// </summary>
        public static string ComposeCommitMessage(IReadOnlyList<ChangelogEntry> entries)
        {
            if (entries.Count == 0) return "";
            if (entries.Count == 1)
            {
                var single = entries[0];
                return single.Details.Count == 0 ? single.Summary : single.Summary + "\n\n" + string.Join("\n", single.Details);
            }
            var joined = string.Join("; ", entries.Select(e => e.Summary));
            var subject = joined.Length <= MaxSubjectLength ? joined : $"{entries[0].Summary} (+{entries.Count - 1} more)";
            return subject + "\n\n" + string.Join("\n", entries.Select(e => e.ToMarkdown()));
        }

        /// <summary>
        /// After a push committed the entries in <paramref name="committedText"/>, removes them from the file, keeping any entry added or
        /// changed since. Deletes the file when nothing is left.
        /// </summary>
        public static void RemoveCommitted(string repositoryRoot, string committedText)
        {
            var path = PathFor(repositoryRoot);
            if (!File.Exists(path)) return;
            var committed = Parse(committedText).Select(e => e.ToMarkdown()).ToList();
            var remaining = new List<string>();
            foreach (var entry in Parse(File.ReadAllText(path)).Select(e => e.ToMarkdown()))
            {
                int index = committed.IndexOf(entry);
                if (index >= 0) committed.RemoveAt(index); // each committed entry removes one copy, so a repeated entry added later survives
                else remaining.Add(entry);
            }
            if (remaining.Count == 0) File.Delete(path);
            else File.WriteAllText(path, string.Join("\n", remaining) + "\n");
        }

        /// <summary>
        /// After a commit, removes entries in <paramref name="committedText"/> and prunes any stale entries whose referenced files
        /// have no remaining changes in <paramref name="remainingChangedPaths"/>. Deletes the file when nothing is left.
        /// Returns the number of entries removed.
        /// </summary>
        public static int RemoveCommittedAndStale(string repositoryRoot, string committedText, IEnumerable<string> remainingChangedPaths)
        {
            var path = PathFor(repositoryRoot);
            if (!File.Exists(path)) return 0;

            var committed = string.IsNullOrEmpty(committedText)
                ? new List<string>()
                : Parse(committedText).Select(e => e.ToMarkdown()).ToList();
            var remainingPaths = (remainingChangedPaths ?? Array.Empty<string>())
                .Select(NormalizePath)
                .Where(p => p.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var kept = new List<string>();
            int removed = 0;
            foreach (var entry in Parse(File.ReadAllText(path)))
            {
                var markdown = entry.ToMarkdown();
                int index = committed.IndexOf(markdown);
                if (index >= 0)
                {
                    committed.RemoveAt(index);
                    removed++;
                }
                else if (!MatchesAnyPath(entry, remainingPaths))
                {
                    removed++;
                }
                else
                {
                    kept.Add(markdown);
                }
            }

            if (removed == 0) return 0;
            if (kept.Count == 0) File.Delete(path);
            else File.WriteAllText(path, string.Join("\n", kept) + "\n");
            return removed;
        }
    }
}
