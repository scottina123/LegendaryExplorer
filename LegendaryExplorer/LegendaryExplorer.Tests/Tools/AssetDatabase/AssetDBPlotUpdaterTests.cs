using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using BinaryPack;
using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorer.Tools.AssetDatabase.Filters;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.PlotDatabase;
using LegendaryExplorerCore.PlotDatabase.Databases;
using LegendaryExplorerCore.PlotDatabase.PlotElements;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.Tools.AssetDatabase;

[TestClass]
public class AssetDBPlotUpdaterTests
{
    [ClassInitialize]
    public static void ClassInit(TestContext _)
    {
        LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);
    }

    [TestCleanup]
    public void Cleanup()
    {
        PlotDatabases.ResetUserTransitionLabels();
        PlotDatabases.ResetUserConditionalLabels();
    }

    [TestMethod]
    public async Task IncrementalUpdate_ScansNewAndModifiedCndAndStateEventMaps_AndPreservesOtherTables()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lex_assetdb_plot_{Guid.NewGuid():N}");
        string gameRoot = Path.Combine(tempDir, "Game");
        string baseCooked = Path.Combine(gameRoot, "BIOGame", "CookedPCConsole");
        string modCooked = Path.Combine(gameRoot, "BIOGame", "DLC", "DLC_MOD_PlotTest", "CookedPCConsole");
        Directory.CreateDirectory(baseCooked);
        Directory.CreateDirectory(modCooked);

        try
        {
            // 1. Basegame .cnd (already indexed at FileKey 0) — conditional 999 was removed, conditional 100 remains
            WriteCndFile(Path.Combine(baseCooked, "Conditionals.cnd"),
            [
                (100, "((plot.bools[10] == Bool true) && (plot.ints[20] == i1))")
            ]);

            // 2. Brand-new mod .cnd (not yet in AssetDB.FileList)
            WriteCndFile(Path.Combine(modCooked, "ConditionalsDLC_MOD_PlotTest.cnd"),
            [
                (9500, "((plot.bools[9501] == Bool true) && (plot.floats[9502] > f1))")
            ]);

            // 3. Brand-new mod package with BioStateEventMap (not yet in AssetDB.FileList)
            string modStartupPath = Path.Combine(modCooked, "Startup_MOD_PlotTest.pcc");
            WriteStateEventMapPackage(modStartupPath, MEGame.LE3,
            [
                new BioStateEventMap.BioStateEvent
                {
                    ID = 9600,
                    Elements =
                    [
                        new BioStateEventMap.BioStateEventElementBool { Type = BioStateEventMap.BioStateEventElementType.Bool, GlobalBool = 9501, NewState = true },
                        new BioStateEventMap.BioStateEventElementInt { Type = BioStateEventMap.BioStateEventElementType.Int, GlobalInt = 9503, NewValue = 42 },
                        new BioStateEventMap.BioStateEventElementConsequence { Type = BioStateEventMap.BioStateEventElementType.Consequence, Consequence = 9601 }
                    ]
                }
            ]);

            // 4. Create initial AssetDBLE3.zip with existing ClassRecords, Tags, Dialogue usages, and stale CndFile usages
            var initialDb = new AssetDB
            {
                Game = MEGame.LE3,
                GenerationDate = DateTime.Now.AddDays(-1).ToString(),
                DatabaseVersion = AssetDatabaseWindow.dbCurrentBuild,
                Localization = MELocalization.INT,
                ContentDir = ["Unknown", "BioGame"],
                FileList =
                [
                    new FileNameDirKeyPair("Conditionals.cnd", 1),
                    new FileNameDirKeyPair("BioD_Existing.pcc", 1)
                ],
                ClassRecords =
                [
                    new ClassRecord("SFXGameObject", 1, 5, "Object", [], [new ClassUsage(1, 5, false, false)])
                ],
                Tags =
                [
                    new TagRecord { Tag = "KeepMeTag", Usages = [new TagUsage(1, 7, false, false, "Obj", "Actor", TagUsageContext.TaggedObject, "KeepMeTag")] }
                ]
            };

            initialDb.PlotUsages.Bools.Add(new PlotRecord(PlotRecordType.Bool, 10)
            {
                Usages =
                [
                    new PlotUsage(1, 22, false, PlotUsageContext.Dialogue, 12345),
                    new PlotUsage(0, 100, false, PlotUsageContext.CndFile, 100) // stale CndFile usage to be refreshed without duplication
                ]
            });
            initialDb.PlotUsages.Conditionals.Add(new PlotRecord(PlotRecordType.Conditional, 999)
            {
                BaseUsage = new PlotUsage(0, 999, false, PlotUsageContext.CndFile, 999) // removed from Conditionals.cnd
            });
            initialDb.PlotUsages.Transitions.Add(new PlotRecord(PlotRecordType.Transition, 500)
            {
                Usages = [new PlotUsage(1, 33, false, PlotUsageContext.Dialogue, 54321)]
            });

            string dbPath = Path.Combine(tempDir, "AssetDBLE3.zip");
            WriteAssetDbZip(dbPath, MEGame.LE3, initialDb);

            // 5. Run incremental update
            AssetDBPlotUpdateResult result = await AssetDBPlotUpdater.UpdatePlotDefinitionsAsync(MEGame.LE3, dbPath, gameRoot);
            Assert.IsTrue(result.Success, result.ErrorMessage);
            Assert.AreEqual(2, result.ScannedCndFiles);
            Assert.AreEqual(1, result.ScannedPackageFiles);
            Assert.AreEqual(2, result.AddedFileEntries);

            // 6. Reload from disk and verify everything persisted cleanly
            AssetDB reloaded = ReadAssetDbZip(dbPath, MEGame.LE3);
            Assert.IsNotNull(reloaded);

            // Non-plot tables untouched
            Assert.HasCount(1, reloaded.ClassRecords);
            Assert.AreEqual("SFXGameObject", reloaded.ClassRecords[0].Class);
            Assert.HasCount(1, reloaded.Tags);
            Assert.AreEqual("KeepMeTag", reloaded.Tags[0].Tag);

            // Existing FileList indices preserved, new mod files appended
            Assert.AreEqual("Conditionals.cnd", reloaded.FileList[0].FileName);
            Assert.AreEqual("BioD_Existing.pcc", reloaded.FileList[1].FileName);
            Assert.HasCount(4, reloaded.FileList);

            // Conditionals: 100 and 9500 present, deleted 999 pruned
            PlotRecord cond100 = reloaded.PlotUsages.Conditionals.SingleOrDefault(r => r.ElementID == 100);
            PlotRecord cond9500 = reloaded.PlotUsages.Conditionals.SingleOrDefault(r => r.ElementID == 9500);
            Assert.IsNotNull(cond100?.BaseUsage);
            Assert.AreEqual(PlotUsageContext.CndFile, cond100.BaseUsage.Context);
            Assert.AreEqual(0, cond100.BaseUsage.FileKey);
            Assert.IsNotNull(cond9500?.BaseUsage);
            Assert.AreEqual(PlotUsageContext.CndFile, cond9500.BaseUsage.Context);
            Assert.IsTrue(cond9500.BaseUsage.IsMod);
            Assert.AreEqual("ConditionalsDLC_MOD_PlotTest.cnd", reloaded.FileList[cond9500.BaseUsage.FileKey].FileName);
            Assert.IsNull(reloaded.PlotUsages.Conditionals.SingleOrDefault(r => r.ElementID == 999));

            // Transitions: 500 dialogue usage preserved, 9600 defined, 9601 referenced as consequence
            PlotRecord trans500 = reloaded.PlotUsages.Transitions.SingleOrDefault(r => r.ElementID == 500);
            Assert.IsNotNull(trans500);
            Assert.AreEqual(1, trans500.Usages.Count(u => u.Context == PlotUsageContext.Dialogue));

            PlotRecord trans9600 = reloaded.PlotUsages.Transitions.SingleOrDefault(r => r.ElementID == 9600);
            Assert.IsNotNull(trans9600?.BaseUsage);
            Assert.AreEqual(PlotUsageContext.Transition, trans9600.BaseUsage.Context);
            Assert.AreEqual(9600, trans9600.BaseUsage.ContainerID);
            Assert.AreEqual("Startup_MOD_PlotTest.pcc", reloaded.FileList[trans9600.BaseUsage.FileKey].FileName);
            Assert.IsTrue(trans9600.BaseUsage.IsMod);

            PlotRecord trans9601 = reloaded.PlotUsages.Transitions.SingleOrDefault(r => r.ElementID == 9601);
            Assert.IsNotNull(trans9601);
            Assert.AreEqual(1, trans9601.Usages.Count(u => u.Context == PlotUsageContext.Transition && u.ContainerID == 9600));

            // Referenced Bools / Ints / Floats updated without losing Dialogue usages or duplicating
            PlotRecord bool10 = reloaded.PlotUsages.Bools.Single(r => r.ElementID == 10);
            Assert.AreEqual(1, bool10.Usages.Count(u => u.Context == PlotUsageContext.Dialogue));
            Assert.AreEqual(1, bool10.Usages.Count(u => u.Context == PlotUsageContext.CndFile));

            PlotRecord bool9501 = reloaded.PlotUsages.Bools.Single(r => r.ElementID == 9501);
            Assert.AreEqual(1, bool9501.Usages.Count(u => u.Context == PlotUsageContext.CndFile && u.ContainerID == 9500));
            Assert.AreEqual(1, bool9501.Usages.Count(u => u.Context == PlotUsageContext.Transition && u.ContainerID == 9600));

            Assert.IsNotNull(reloaded.PlotUsages.Ints.SingleOrDefault(r => r.ElementID == 20));
            Assert.IsNotNull(reloaded.PlotUsages.Ints.SingleOrDefault(r => r.ElementID == 9503));
            Assert.IsNotNull(reloaded.PlotUsages.Floats.SingleOrDefault(r => r.ElementID == 9502));

            // 7. Running a second time must be idempotent (no duplicate usages or extra FileList entries)
            AssetDBPlotUpdateResult secondResult = await AssetDBPlotUpdater.UpdatePlotDefinitionsAsync(MEGame.LE3, dbPath, gameRoot);
            Assert.IsTrue(secondResult.Success, secondResult.ErrorMessage);
            Assert.AreEqual(0, secondResult.AddedFileEntries);
            Assert.AreEqual(0, secondResult.AddedTransitions);
            Assert.AreEqual(0, secondResult.AddedConditionals);

            AssetDB reloadedTwice = ReadAssetDbZip(dbPath, MEGame.LE3);
            Assert.HasCount(2, reloadedTwice.PlotUsages.Bools.Single(r => r.ElementID == 10).Usages);
            Assert.HasCount(2, reloadedTwice.PlotUsages.Bools.Single(r => r.ElementID == 9501).Usages);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [TestMethod]
    public async Task IncrementalUpdate_SyncsModPlotDatabaseAndUserSemanticLabels()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lex_assetdb_modplot_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        var modDb = new ModPlotDatabase("TestSyncMod", ModPlotContainer.StartingModId + 50000);
        modDb.Game = MEGame.LE3;
        var modTransition = new PlotTransition(97001, 0, "Mod_Fallback_Transition", PlotElementType.Transition, modDb.ModRoot);
        var modConditional = new PlotConditional(97002, 0, "Mod_Fallback_Conditional", PlotElementType.Conditional, modDb.ModRoot);
        modDb.Transitions[modTransition.PlotId] = modTransition;
        modDb.Conditionals[modConditional.PlotId] = modConditional;

        PlotDatabases.Le3ModContainer.AddMod(modDb);
        try
        {
            PlotDatabases.LoadUserTransitionLabels(tempDir);
            PlotDatabases.LoadUserConditionalLabels(tempDir);
            PlotDatabases.SetUserTransitionLabel(97001, MEGame.LE3, "My Semantic Transition", tempDir);
            PlotDatabases.SetUserConditionalLabel(97002, MEGame.LE3, "My Semantic Conditional", tempDir);

            var initialDb = new AssetDB
            {
                Game = MEGame.LE3,
                GenerationDate = DateTime.Now.ToString(),
                DatabaseVersion = AssetDatabaseWindow.dbCurrentBuild,
                Localization = MELocalization.INT,
                ContentDir = ["Unknown"]
            };

            string dbPath = Path.Combine(tempDir, "AssetDBLE3.zip");
            WriteAssetDbZip(dbPath, MEGame.LE3, initialDb);

            AssetDBPlotUpdateResult result = await AssetDBPlotUpdater.UpdatePlotDefinitionsAsync(MEGame.LE3, dbPath, gameRoot: null);
            Assert.IsTrue(result.Success, result.ErrorMessage);
            Assert.IsGreaterThanOrEqualTo(1, result.SyncedModPlotTransitions);
            Assert.IsGreaterThanOrEqualTo(1, result.SyncedModPlotConditionals);

            PlotRecord transRec = result.UpdatedDatabase.PlotUsages.Transitions.SingleOrDefault(r => r.ElementID == 97001);
            PlotRecord condRec = result.UpdatedDatabase.PlotUsages.Conditionals.SingleOrDefault(r => r.ElementID == 97002);
            Assert.IsNotNull(transRec);
            Assert.IsNotNull(condRec);
            Assert.AreEqual("My Semantic Transition", transRec.Path);
            Assert.AreEqual("My Semantic Conditional", condRec.Path);
            Assert.Contains("My Semantic Transition", transRec.DisplayText);
            Assert.Contains("My Semantic Conditional", condRec.DisplayText);
        }
        finally
        {
            PlotDatabases.Le3ModContainer.RemoveMod(modDb);
            PlotDatabases.ResetUserTransitionLabels();
            PlotDatabases.ResetUserConditionalLabels();
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [TestMethod]
    public async Task IncrementalUpdate_ReturnsHelpfulErrorWhenMissingOrOutdated()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lex_assetdb_err_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string missingPath = Path.Combine(tempDir, "Missing.zip");
            AssetDBPlotUpdateResult missingResult = await AssetDBPlotUpdater.UpdatePlotDefinitionsAsync(MEGame.LE3, missingPath, null);
            Assert.IsFalse(missingResult.Success);
            Assert.Contains("Generate", missingResult.ErrorMessage, StringComparison.OrdinalIgnoreCase);

            string outdatedPath = Path.Combine(tempDir, "Outdated.zip");
            using (var archive = ZipFile.Open(outdatedPath, ZipArchiveMode.Create))
            {
                var entry = archive.CreateEntry("MasterDB.LE3_100.bin");
                using var stream = entry.Open();
                stream.WriteByte(0);
            }

            AssetDBPlotUpdateResult outdatedResult = await AssetDBPlotUpdater.UpdatePlotDefinitionsAsync(MEGame.LE3, outdatedPath, null);
            Assert.IsFalse(outdatedResult.Success);
            Assert.Contains("outdated", outdatedResult.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [TestMethod]
    public void ResolveTargetDatabaseGame_PrefersRequestedGameAndFallsBackToCounterpart()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lex_assetdb_resolve_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string le3Path = Path.Combine(tempDir, "AssetDBLE3.zip");
            string me3Path = Path.Combine(tempDir, "AssetDBME3.zip");
            Func<MEGame, string> resolver = g => Path.Combine(tempDir, $"AssetDB{g}.zip");

            // Neither exists -> keeps preferred game
            Assert.AreEqual(MEGame.LE3, AssetDBPlotUpdater.ResolveTargetDatabaseGame(MEGame.LE3, resolver));

            // Only ME3 exists -> falls back to ME3
            File.WriteAllBytes(me3Path, []);
            Assert.AreEqual(MEGame.ME3, AssetDBPlotUpdater.ResolveTargetDatabaseGame(MEGame.LE3, resolver));

            // Both exist -> prefers LE3
            File.WriteAllBytes(le3Path, []);
            Assert.AreEqual(MEGame.LE3, AssetDBPlotUpdater.ResolveTargetDatabaseGame(MEGame.LE3, resolver));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [TestMethod]
    public void ResolveTargetDatabaseGameForFile_DetectsInstalledGameAndFallsBackCleanly()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lex_assetdb_filegame_{Guid.NewGuid():N}");
        string le3Root = Path.Combine(tempDir, "Game", "ME3");
        string me3Root = Path.Combine(tempDir, "OT", "Mass Effect 3");
        Directory.CreateDirectory(le3Root);
        Directory.CreateDirectory(me3Root);
        try
        {
            Func<MEGame, string> gamePathResolver = g => g switch
            {
                MEGame.LE3 => le3Root,
                MEGame.ME3 => me3Root,
                _ => null
            };
            Func<MEGame, string> dbPathResolver = g => Path.Combine(tempDir, $"AssetDB{g}.zip");
            File.WriteAllBytes(Path.Combine(tempDir, "AssetDBME3.zip"), []);

            string le3Cnd = Path.Combine(le3Root, "BioGame", "CookedPCConsole", "Conditionals.cnd");
            string me3Cnd = Path.Combine(me3Root, "BIOGame", "CookedPCConsole", "Conditionals.cnd");
            string otherCnd = Path.Combine(tempDir, "Standalone", "Conditionals.cnd");

            Assert.AreEqual(MEGame.LE3, AssetDBPlotUpdater.ResolveTargetDatabaseGameForFile(le3Cnd, MEGame.LE3, gamePathResolver, dbPathResolver));
            Assert.AreEqual(MEGame.ME3, AssetDBPlotUpdater.ResolveTargetDatabaseGameForFile(me3Cnd, MEGame.LE3, gamePathResolver, dbPathResolver));
            Assert.AreEqual(MEGame.ME3, AssetDBPlotUpdater.ResolveTargetDatabaseGameForFile(otherCnd, MEGame.LE3, gamePathResolver, dbPathResolver));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [TestMethod]
    public void PlotElementFilter_MatchesSemanticNameFallbackPathAndIdForConditionalsAndTransitions()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lex_assetdb_search_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            PlotDatabases.LoadUserConditionalLabels(tempDir);
            PlotDatabases.LoadUserTransitionLabels(tempDir);

            var baseConditional = PlotDatabases.Le3PlotDatabase.Conditionals.Values.First(c => !string.IsNullOrWhiteSpace(c.Path));
            var baseTransition = PlotDatabases.Le3PlotDatabase.Transitions.Values.First(t => !string.IsNullOrWhiteSpace(t.Path));

            PlotDatabases.SetUserConditionalLabel(baseConditional.PlotId, MEGame.LE3, "Squadmate Romance Ready", tempDir);
            PlotDatabases.SetUserTransitionLabel(baseTransition.PlotId, MEGame.LE3, "Trigger Cabin Invite", tempDir);

            var condRecord = new PlotRecord(PlotRecordType.Conditional, baseConditional.PlotId);
            var transRecord = new PlotRecord(PlotRecordType.Transition, baseTransition.PlotId);
            var boolUsageFromCond = new PlotUsage(0, baseConditional.PlotId, false, PlotUsageContext.CndFile, baseConditional.PlotId);
            var boolUsageFromTrans = new PlotUsage(1, 5, false, PlotUsageContext.Transition, baseTransition.PlotId);
            var boolRecord = new PlotRecord(PlotRecordType.Bool, 42)
            {
                Usages = [boolUsageFromCond, boolUsageFromTrans]
            };

            condRecord.LoadPath(MEGame.LE3);
            transRecord.LoadPath(MEGame.LE3);
            boolRecord.LoadPath(MEGame.LE3);

            var filters = new AssetFilters(new FileListSpecification());
            filters.SetGame(MEGame.LE3);

            // Search by user semantic name (case-insensitive, with surrounding spaces)
            filters.SetSearch("  romance ready ");
            Assert.IsTrue(filters.PlotElementFilter.Filter(condRecord));
            Assert.IsFalse(filters.PlotElementFilter.Filter(transRecord));

            filters.SetSearch("cabin invite");
            Assert.IsTrue(filters.PlotElementFilter.Filter(transRecord));
            Assert.IsFalse(filters.PlotElementFilter.Filter(condRecord));

            // Search by BioWare fallback path still matches even when overridden by a semantic name
            filters.SetSearch(baseConditional.Label);
            Assert.IsTrue(filters.PlotElementFilter.Filter(condRecord));

            filters.SetSearch(baseTransition.Label);
            Assert.IsTrue(filters.PlotElementFilter.Filter(transRecord));

            // Search by numeric ID still matches
            filters.SetSearch(baseConditional.PlotId.ToString());
            Assert.IsTrue(filters.PlotElementFilter.Filter(condRecord));

            // Live semantic label edit after LoadPath is also searchable immediately
            PlotDatabases.SetUserConditionalLabel(baseConditional.PlotId, MEGame.LE3, "Updated Live Semantic Check", tempDir);
            filters.SetSearch("live semantic check");
            Assert.IsTrue(filters.PlotElementFilter.Filter(condRecord));

            // PlotUsage container labels resolve semantic names and fallback labels
            Assert.AreEqual("Squadmate Romance Ready", boolUsageFromCond.ContainerLabel);
            Assert.AreEqual(" - Squadmate Romance Ready", boolUsageFromCond.ContainerDisplaySuffix);
            Assert.AreEqual(baseConditional.Path, boolUsageFromCond.ContainerFallbackLabel);

            Assert.AreEqual("Trigger Cabin Invite", boolUsageFromTrans.ContainerLabel);
            Assert.AreEqual(" - Trigger Cabin Invite", boolUsageFromTrans.ContainerDisplaySuffix);
            Assert.AreEqual(baseTransition.Path, boolUsageFromTrans.ContainerFallbackLabel);
        }
        finally
        {
            PlotDatabases.ResetUserConditionalLabels();
            PlotDatabases.ResetUserTransitionLabels();
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [TestMethod]
    public void PlotDatabases_UserPlotLabelChanged_FiresForConditionalAndTransitionEdits()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lex_assetdb_evt_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var events = new List<(MEGame Game, PlotElementType Type, int Id)>();
        void Handler(MEGame g, PlotElementType t, int id) => events.Add((g, t, id));

        PlotDatabases.UserPlotLabelChanged += Handler;
        try
        {
            PlotDatabases.LoadUserConditionalLabels(tempDir);
            PlotDatabases.LoadUserTransitionLabels(tempDir);

            PlotDatabases.SetUserConditionalLabel(1234, MEGame.LE3, "Cond Label", tempDir);
            PlotDatabases.SetUserTransitionLabel(5678, MEGame.LE2, "Trans Label", tempDir);
            PlotDatabases.SetUserConditionalLabel(1234, MEGame.LE3, "", tempDir);

            Assert.HasCount(3, events);
            Assert.AreEqual((MEGame.LE3, PlotElementType.Conditional, 1234), events[0]);
            Assert.AreEqual((MEGame.LE2, PlotElementType.Transition, 5678), events[1]);
            Assert.AreEqual((MEGame.LE3, PlotElementType.Conditional, 1234), events[2]);
        }
        finally
        {
            PlotDatabases.UserPlotLabelChanged -= Handler;
            PlotDatabases.ResetUserConditionalLabels();
            PlotDatabases.ResetUserTransitionLabels();
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static void WriteCndFile(string path, IEnumerable<(int Id, string Source)> entries)
    {
        var cnd = new CNDFile
        {
            ConditionalEntries = entries.Select(e => new CNDFile.ConditionalEntry
            {
                ID = e.Id,
                Data = ME3ConditionalsCompiler.Compile(e.Source)
            }).ToList()
        };
        cnd.ToFile(path);
    }

    private static void WriteStateEventMapPackage(string path, MEGame game, List<BioStateEventMap.BioStateEvent> events)
    {
        using IMEPackage pcc = MEPackageHandler.CreateAndOpenPackage(path, game);
        var sfxGamePkg = new ImportEntry(pcc, null, "SFXGame")
        {
            PackageFile = "Core",
            ClassName = "Package"
        };
        pcc.AddImport(sfxGamePkg);
        var stateEventMapClass = new ImportEntry(pcc, sfxGamePkg, "BioStateEventMap")
        {
            PackageFile = "Core",
            ClassName = "Class"
        };
        pcc.AddImport(stateEventMapClass);

        var exp = new ExportEntry(pcc, null, "StateTransitionMap")
        {
            Class = stateEventMapClass
        };
        pcc.AddExport(exp);
        exp.WritePropertiesAndBinary(new PropertyCollection(), new BioStateEventMap { StateEvents = events });
        pcc.Save();
    }

    private static void WriteAssetDbZip(string zipPath, MEGame game, AssetDB db)
    {
        string build = AssetDatabaseWindow.dbCurrentBuild.Trim(' ', '*', '.');
        using var fs = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: true);
        ZipArchiveEntry entry = archive.CreateEntry($"MasterDB.{game}_{build}.bin", CompressionLevel.Fastest);
        using Stream stream = entry.Open();
        BinaryConverter.Serialize(db, stream);
        stream.Flush();
    }

    private static AssetDB ReadAssetDbZip(string zipPath, MEGame game)
    {
        string build = AssetDatabaseWindow.dbCurrentBuild.Trim(' ', '*', '.');
        using var fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Read);
        ZipArchiveEntry entry = archive.Entries.FirstOrDefault(e => e.Name == $"MasterDB.{game}_{build}.bin");
        Assert.IsNotNull(entry);
        using var ms = new MemoryStream((int)entry.Length);
        using (Stream s = entry.Open())
        {
            s.CopyTo(ms);
        }
        return BinaryConverter.Deserialize<AssetDB>(ms.GetBuffer().AsSpan(0, (int)ms.Length));
    }
}
