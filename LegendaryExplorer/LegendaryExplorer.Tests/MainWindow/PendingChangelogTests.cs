using System;
using System.IO;
using LegendaryExplorer.MainWindow.Development;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.MainWindow;

/// <summary>PENDING_CHANGELOG.md, which agents fill in and Settings > Development turns into the commit message.</summary>
[TestClass]
public class PendingChangelogTests
{
    private string _root;

    [TestInitialize]
    public void CreateFolder()
    {
        _root = Path.Combine(Path.GetTempPath(), "LEXChangelog-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    [TestCleanup]
    public void DeleteFolder()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private string FilePath => PendingChangelog.PathFor(_root);

    [TestMethod]
    public void ParsesEntriesWithIndentedDetails()
    {
        var entries = PendingChangelog.Parse("# notes\r\n- First change\r\n  Why it changed\r\n  - a sub point\r\n\r\n* Second change\r\n");
        Assert.AreEqual(2, entries.Count);
        Assert.AreEqual("First change", entries[0].Summary);
        CollectionAssert.AreEqual(new[] { "Why it changed", "- a sub point" }, entries[0].Details as System.Collections.ICollection);
        Assert.AreEqual("Second change", entries[1].Summary);
        Assert.AreEqual(0, entries[1].Details.Count);
    }

    [TestMethod]
    public void OneEntryBecomesSubjectAndBody()
    {
        var message = PendingChangelog.ComposeCommitMessage(PendingChangelog.Parse("- Fix the thing\n  Details here\n"));
        Assert.AreEqual("Fix the thing\n\nDetails here", message);
    }

    [TestMethod]
    public void SeveralEntriesGetASubjectAndAList()
    {
        var shortOnes = PendingChangelog.ComposeCommitMessage(PendingChangelog.Parse("- Fix A\n- Fix B\n  why\n"));
        Assert.AreEqual("Fix A; Fix B\n\n- Fix A\n- Fix B\n  why", shortOnes);

        var longOnes = PendingChangelog.ComposeCommitMessage(PendingChangelog.Parse(
            "- Give the fork its own AppData folder\n- Fill the commit message from the pending changelog\n- Third\n"));
        StringAssert.StartsWith(longOnes, "Give the fork its own AppData folder (+2 more)\n\n- Give the fork");
    }

    [TestMethod]
    public void ReadTextIgnoresMissingAndEmptyFiles()
    {
        Assert.IsNull(PendingChangelog.ReadText(_root));
        File.WriteAllText(FilePath, "\r\n# nothing yet\r\n");
        Assert.IsNull(PendingChangelog.ReadText(_root));
        File.WriteAllText(FilePath, "- Something\r\n");
        Assert.AreEqual("- Something\n", PendingChangelog.ReadText(_root));
    }

    [TestMethod]
    public void RemoveCommittedKeepsEntriesAddedSince()
    {
        File.WriteAllText(FilePath, "- A\n  detail\n- B\n");
        var committed = PendingChangelog.ReadText(_root);
        File.AppendAllText(FilePath, "- C added during the push\n");

        PendingChangelog.RemoveCommitted(_root, committed);

        Assert.AreEqual("- C added during the push\n", File.ReadAllText(FilePath));
    }

    [TestMethod]
    public void RemoveCommittedKeepsEditedEntriesAndDeletesAnEmptyFile()
    {
        File.WriteAllText(FilePath, "- A\n- B\n");
        var committed = PendingChangelog.ReadText(_root);
        File.WriteAllText(FilePath, "- A\n- B revised\n");

        PendingChangelog.RemoveCommitted(_root, committed);
        Assert.AreEqual("- B revised\n", File.ReadAllText(FilePath));

        PendingChangelog.RemoveCommitted(_root, "- B revised\n");
        Assert.IsFalse(File.Exists(FilePath));
    }

    [TestMethod]
    public void ExtractFilesSupportsFilesLineShorthandAndProseFallback()
    {
        var entries = PendingChangelog.Parse(
            "- Explicit repo-relative files\n" +
            "  Updated changelog rules.\n" +
            "  Files: `AGENTS.md`, LegendaryExplorer/LegendaryExplorer/MainWindow/Development/PendingChangelog.cs\n" +
            "- Inline File label with shorthand\n" +
            "  Merged UI changes. Files:\n" +
            "  Dialogs/PlotPickerDialog.xaml(.cs), SharedUI\\ToolBarBehavior.cs.\n" +
            "- Prose fallback without Files label\n" +
            "  Updated StateEventMapView.xaml and StateEventMapView.xaml.cs.\n" +
            "- Entry with no files mentioned\n" +
            "  General cleanup without paths.\n");

        CollectionAssert.AreEqual(
            new[] { "AGENTS.md", "LegendaryExplorer/LegendaryExplorer/MainWindow/Development/PendingChangelog.cs" },
            (System.Collections.ICollection)PendingChangelog.ExtractFiles(entries[0]));

        CollectionAssert.AreEqual(
            new[] { "Dialogs/PlotPickerDialog.xaml", "Dialogs/PlotPickerDialog.xaml.cs", "SharedUI/ToolBarBehavior.cs" },
            (System.Collections.ICollection)PendingChangelog.ExtractFiles(entries[1]));

        CollectionAssert.AreEqual(
            new[] { "StateEventMapView.xaml", "StateEventMapView.xaml.cs" },
            (System.Collections.ICollection)PendingChangelog.ExtractFiles(entries[2]));

        Assert.AreEqual(0, PendingChangelog.ExtractFiles(entries[3]).Count);
    }

    [TestMethod]
    public void MatchesPathRequiresExactOrPathBoundarySuffixMatch()
    {
        Assert.IsTrue(PendingChangelog.MatchesPath("AGENTS.md", "AGENTS.md"));
        Assert.IsTrue(PendingChangelog.MatchesPath("Dialogs/PlotPickerDialog.xaml", "LegendaryExplorer/LegendaryExplorer/Dialogs/PlotPickerDialog.xaml"));
        Assert.IsTrue(PendingChangelog.MatchesPath("SharedUI\\ToolBarBehavior.cs", "LegendaryExplorer/LegendaryExplorer/SharedUI/ToolBarBehavior.cs"));
        Assert.IsTrue(PendingChangelog.MatchesPath("PlotPickerDialog.xaml", "LegendaryExplorer/LegendaryExplorer/Dialogs/PlotPickerDialog.xaml"));

        Assert.IsFalse(PendingChangelog.MatchesPath("PickerDialog.xaml", "LegendaryExplorer/LegendaryExplorer/Dialogs/PlotPickerDialog.xaml"));
        Assert.IsFalse(PendingChangelog.MatchesPath("Dialogs/PlotPickerDialog.xaml", "LegendaryExplorer/LegendaryExplorer/Tools/PlotEditor/StateEventMapView.xaml"));
    }

    [TestMethod]
    public void FilterForPathsExcludesStaleUntickedAndFilelessEntries()
    {
        var entries = PendingChangelog.Parse(
            "- Already pushed UI change\n" +
            "  Old plot picker change.\n" +
            "  Files: LegendaryExplorer/LegendaryExplorer/Dialogs/PlotPickerDialog.xaml\n" +
            "- Currently ticked change\n" +
            "  Updated changelog matching.\n" +
            "  Files: AGENTS.md, LegendaryExplorer/LegendaryExplorer/MainWindow/Development/PendingChangelog.cs\n" +
            "- Currently changed but unticked\n" +
            "  Edited another tool.\n" +
            "  Files: LegendaryExplorer/LegendaryExplorer/Tools/PlotEditor/StateEventMapView.xaml\n" +
            "- Entry without files\n" +
            "  Cannot be tied to any file.\n");

        var matched = PendingChangelog.FilterForPaths(entries, new[] { "AGENTS.md" });
        Assert.AreEqual(1, matched.Count);
        Assert.AreEqual("Currently ticked change", matched[0].Summary);

        Assert.AreEqual(0, PendingChangelog.FilterForPaths(entries, Array.Empty<string>()).Count);
    }

    [TestMethod]
    public void RemoveCommittedAndStalePrunesAlreadyPushedEntriesAndKeepsStillChangedOnes()
    {
        File.WriteAllText(FilePath,
            "- Stale UI entry already pushed\n" +
            "  Files: LegendaryExplorer/LegendaryExplorer/Dialogs/PlotPickerDialog.xaml\n" +
            "- Committed now\n" +
            "  Files: AGENTS.md\n" +
            "- Still uncommitted in working tree\n" +
            "  Files: LegendaryExplorer/LegendaryExplorer/MainWindow/Development/DevelopmentService.cs\n");

        // Even when the user typed a custom commit message (committedText == null), entries with no remaining changed files are pruned
        int removed = PendingChangelog.RemoveCommittedAndStale(
            _root,
            committedText: null,
            remainingChangedPaths: new[] { "LegendaryExplorer/LegendaryExplorer/MainWindow/Development/DevelopmentService.cs" });

        Assert.AreEqual(2, removed);
        var remaining = PendingChangelog.Parse(File.ReadAllText(FilePath));
        Assert.AreEqual(1, remaining.Count);
        Assert.AreEqual("Still uncommitted in working tree", remaining[0].Summary);

        // Once no changed files remain, the file is deleted
        int removedLast = PendingChangelog.RemoveCommittedAndStale(_root, committedText: null, remainingChangedPaths: Array.Empty<string>());
        Assert.AreEqual(1, removedLast);
        Assert.IsFalse(File.Exists(FilePath));
    }
}
