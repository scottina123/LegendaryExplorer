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
}
