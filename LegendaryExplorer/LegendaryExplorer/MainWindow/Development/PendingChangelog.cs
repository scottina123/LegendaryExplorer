using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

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
    /// PENDING_CHANGELOG.md at the repository root: coding agents add an entry for every change they make (see AGENTS.md), and
    /// Settings > Development fills the commit message in from it, then removes the entries a push committed. The file is gitignored.
    /// Format: one "- summary" line per change, with any detail lines indented under it.
    /// </summary>
    public static class PendingChangelog
    {
        public const string FileName = "PENDING_CHANGELOG.md";
        private const int MaxSubjectLength = 72;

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
    }
}
