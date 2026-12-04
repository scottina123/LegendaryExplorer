using System;
using System.IO;
using LegendaryExplorer.Misc;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.Misc;

/// <summary>
/// The fork's own %APPDATA% folder, seeded once from the folder official LEX builds use. Runs in throwaway folders.
/// </summary>
[TestClass]
public class AppDataMigrationTests
{
    private string _root;
    private string _shared;
    private string _fork;

    [TestInitialize]
    public void CreateFolders()
    {
        _root = Path.Combine(Path.GetTempPath(), "LEXAppData-" + Guid.NewGuid().ToString("N"));
        _shared = Path.Combine(_root, "LegendaryExplorer");
        _fork = Path.Combine(_root, "LegendaryExplorerFork");
        Directory.CreateDirectory(Path.Combine(_shared, "PackageEditor"));
        File.WriteAllText(Path.Combine(_shared, "appsettings.json"), "{\"favorites\":1}");
        File.WriteAllText(Path.Combine(_shared, "PackageEditor", "RECENTFILES"), "a.pcc");
        Directory.CreateDirectory(Path.Combine(_shared, "CutsceneCorpus", "LE3"));
        File.WriteAllText(Path.Combine(_shared, "CutsceneCorpus", "LE3", "manifest.json"), "corpus");
        Directory.CreateDirectory(Path.Combine(_shared, "LE3MaterialCompiler"));
        File.WriteAllText(Path.Combine(_shared, "LE3MaterialCompiler", "x.bin"), "x");
    }

    [TestCleanup]
    public void DeleteFolders()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    [TestMethod]
    public void FirstRunCopiesSharedSettingsAndLeavesThemForOtherBuilds()
    {
        var result = AppDataMigration.EnsureForkFolder(_fork, _shared);

        Assert.AreEqual(_fork + Path.DirectorySeparatorChar, result);
        Assert.AreEqual("{\"favorites\":1}", File.ReadAllText(Path.Combine(_fork, "appsettings.json")));
        Assert.AreEqual("a.pcc", File.ReadAllText(Path.Combine(_fork, "PackageEditor", "RECENTFILES")));
        // Official builds keep their own copy
        Assert.IsTrue(File.Exists(Path.Combine(_shared, "appsettings.json")));
        Assert.IsTrue(File.Exists(Path.Combine(_shared, "PackageEditor", "RECENTFILES")));
        // Fork-only caches move; the unused compiler cache stays behind
        Assert.AreEqual("corpus", File.ReadAllText(Path.Combine(_fork, "CutsceneCorpus", "LE3", "manifest.json")));
        Assert.IsFalse(Directory.Exists(Path.Combine(_shared, "CutsceneCorpus")));
        Assert.IsFalse(Directory.Exists(Path.Combine(_fork, "LE3MaterialCompiler")));
        Assert.IsTrue(Directory.Exists(Path.Combine(_shared, "LE3MaterialCompiler")));
        Assert.IsFalse(Directory.Exists(_fork + AppDataMigration.StagingSuffix));
    }

    [TestMethod]
    public void AfterMigrationTheFoldersAreIndependent()
    {
        AppDataMigration.EnsureForkFolder(_fork, _shared);
        File.WriteAllText(Path.Combine(_fork, "appsettings.json"), "fork");
        File.WriteAllText(Path.Combine(_shared, "appsettings.json"), "nightly");
        File.WriteAllText(Path.Combine(_shared, "new-in-nightly.json"), "n");

        AppDataMigration.EnsureForkFolder(_fork, _shared);

        Assert.AreEqual("fork", File.ReadAllText(Path.Combine(_fork, "appsettings.json")));
        Assert.AreEqual("nightly", File.ReadAllText(Path.Combine(_shared, "appsettings.json")));
        Assert.IsFalse(File.Exists(Path.Combine(_fork, "new-in-nightly.json")));
    }

    [TestMethod]
    public void InterruptedMigrationResumesWithoutOverwritingWhatWasAlreadyThere()
    {
        string staging = _fork + AppDataMigration.StagingSuffix;
        Directory.CreateDirectory(staging);
        File.WriteAllText(Path.Combine(staging, "appsettings.json"), "written by the fork");

        AppDataMigration.EnsureForkFolder(_fork, _shared);

        Assert.AreEqual("written by the fork", File.ReadAllText(Path.Combine(_fork, "appsettings.json")));
        Assert.AreEqual("a.pcc", File.ReadAllText(Path.Combine(_fork, "PackageEditor", "RECENTFILES")));
        Assert.IsFalse(Directory.Exists(staging));
    }

    [TestMethod]
    public void NoSharedFolderStartsEmpty()
    {
        Directory.Delete(_shared, true);
        AppDataMigration.EnsureForkFolder(_fork, _shared);
        Assert.IsTrue(Directory.Exists(_fork));
        Assert.AreEqual(0, Directory.GetFileSystemEntries(_fork).Length);
    }
}
