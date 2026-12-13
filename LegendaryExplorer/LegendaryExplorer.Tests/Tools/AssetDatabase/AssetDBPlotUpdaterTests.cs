using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using BinaryPack;
using ClosedXML.Excel;
using LegendaryExplorer.Dialogs;
using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorer.Tools.AssetDatabase.Filters;
using LegendaryExplorer.UserControls.ExportLoaderControls;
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
        PlotDatabases.ResetAllUserPlotLabels();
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

    [TestMethod]
    public void PlotPickerDialog_BuildCatalogAndSearch_MatchesSemanticBioWareAndId()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lex_plotpicker_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            PlotDatabases.LoadUserConditionalLabels(tempDir);
            PlotDatabases.LoadUserTransitionLabels(tempDir);

            var baseConditional = PlotDatabases.Le3PlotDatabase.Conditionals.Values.First(c => !string.IsNullOrWhiteSpace(c.Path));
            var baseTransition = PlotDatabases.Le3PlotDatabase.Transitions.Values.First(t => !string.IsNullOrWhiteSpace(t.Path));
            const int customCondId = 995123;
            const int assetDbOnlyTransId = 995456;

            PlotDatabases.SetUserConditionalLabel(baseConditional.PlotId, MEGame.LE3, "Squadmate Cabin Ready", tempDir);
            PlotDatabases.SetUserTransitionLabel(baseTransition.PlotId, MEGame.LE3, "Start Citadel Party", tempDir);
            PlotDatabases.SetUserConditionalLabel(customCondId, MEGame.LE3, "Brand New Mod Check", tempDir);

            var plotUsages = new PlotUsageDB();
            plotUsages.Transitions.Add(new PlotRecord(PlotRecordType.Transition, assetDbOnlyTransId)
            {
                Usages = [new PlotUsage(0, 10, true, PlotUsageContext.Dialogue, 100)]
            });
            plotUsages.Conditionals.Add(new PlotRecord(PlotRecordType.Conditional, baseConditional.PlotId)
            {
                Usages =
                [
                    new PlotUsage(0, 11, false, PlotUsageContext.Sequence),
                    new PlotUsage(1, 12, false, PlotUsageContext.Dialogue, 200)
                ]
            });

            PlotPickerCatalog catalog = PlotPickerDialog.BuildCatalog(MEGame.LE3, plotUsages);
            Assert.IsTrue(catalog.LoadedFromAssetDatabase);

            PlotPickerEntry condEntry = catalog.Conditionals.Single(e => e.ElementID == baseConditional.PlotId);
            Assert.AreEqual("Squadmate Cabin Ready", condEntry.DisplayName);
            Assert.AreEqual(baseConditional.Path, condEntry.SecondaryPath);
            Assert.AreEqual("2", condEntry.UsageCountDisplay);
            Assert.IsTrue(condEntry.MatchesSearch("cabin ready"));
            Assert.IsTrue(condEntry.MatchesSearch("ready squadmate"));
            Assert.IsTrue(condEntry.MatchesSearch(baseConditional.Label));
            Assert.IsTrue(condEntry.MatchesSearch(baseConditional.PlotId.ToString()));
            Assert.IsFalse(condEntry.MatchesSearch("totally_unrelated_xyz"));

            PlotPickerEntry customCondEntry = catalog.Conditionals.Single(e => e.ElementID == customCondId);
            Assert.AreEqual("Brand New Mod Check", customCondEntry.DisplayName);
            Assert.AreEqual("—", customCondEntry.UsageCountDisplay);
            Assert.IsTrue(customCondEntry.MatchesSearch("new mod"));

            PlotPickerEntry transEntry = catalog.Transitions.Single(e => e.ElementID == baseTransition.PlotId);
            Assert.AreEqual("Start Citadel Party", transEntry.DisplayName);
            Assert.IsTrue(transEntry.MatchesSearch("citadel party"));
            Assert.IsTrue(transEntry.MatchesSearch(baseTransition.Label));

            PlotPickerEntry assetOnlyTrans = catalog.Transitions.Single(e => e.ElementID == assetDbOnlyTransId);
            Assert.AreEqual("1", assetOnlyTrans.UsageCountDisplay);
            Assert.IsTrue(assetOnlyTrans.MatchesSearch(assetDbOnlyTransId.ToString()));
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
    public void InterpreterExportLoader_GetPlotPickerType_MapsSequenceAndDialoguePlotProperties()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lex_interp_plot_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string pkgPath = Path.Combine(tempDir, "TestSeq.pcc");
            using IMEPackage pcc = MEPackageHandler.CreateAndOpenPackage(pkgPath, MEGame.LE3);

            ExportEntry MakeExport(string className)
            {
                var pkgImport = new ImportEntry(pcc, null, "SFXGame") { PackageFile = "Core", ClassName = "Package" };
                pcc.AddImport(pkgImport);
                var clsImport = new ImportEntry(pcc, pkgImport, className) { PackageFile = "Core", ClassName = "Class" };
                pcc.AddImport(clsImport);
                var exp = new ExportEntry(pcc, null, className + "_0") { Class = clsImport };
                pcc.AddExport(exp);
                return exp;
            }

            var mIndex = new IntProperty(123, "m_nIndex");
            Assert.AreEqual(PlotRecordType.Conditional, InterpreterExportLoader.GetPlotPickerType(mIndex, null, MakeExport("BioSeqAct_PMCheckConditional")));
            Assert.AreEqual(PlotRecordType.Transition, InterpreterExportLoader.GetPlotPickerType(mIndex, null, MakeExport("BioSeqAct_PMExecuteTransition")));
            Assert.AreEqual(PlotRecordType.Transition, InterpreterExportLoader.GetPlotPickerType(mIndex, null, MakeExport("BioSeqAct_PMExecuteConsequence")));
            Assert.AreEqual(PlotRecordType.Bool, InterpreterExportLoader.GetPlotPickerType(mIndex, null, MakeExport("BioSeqAct_PMCheckState")));
            Assert.AreEqual(PlotRecordType.Bool, InterpreterExportLoader.GetPlotPickerType(mIndex, null, MakeExport("BioSeqVar_StoryManagerBool")));
            Assert.AreEqual(PlotRecordType.Int, InterpreterExportLoader.GetPlotPickerType(mIndex, null, MakeExport("BioSeqVar_StoryManagerInt")));
            Assert.AreEqual(PlotRecordType.Float, InterpreterExportLoader.GetPlotPickerType(mIndex, null, MakeExport("BioSeqVar_StoryManagerFloat")));

            ExportEntry convExport = MakeExport("BioConversation");
            var condStructTrue = new StructProperty("BioDialogEntryNode", new PropertyCollection { new BoolProperty(true, "bFireConditional") });
            var condStructFalse = new StructProperty("BioDialogEntryNode", new PropertyCollection { new BoolProperty(false, "bFireConditional") });
            Assert.AreEqual(PlotRecordType.Conditional, InterpreterExportLoader.GetPlotPickerType(new IntProperty(50, "nConditionalFunc"), condStructTrue, convExport));
            Assert.AreEqual(PlotRecordType.Bool, InterpreterExportLoader.GetPlotPickerType(new IntProperty(50, "nConditionalFunc"), condStructFalse, convExport));
            Assert.AreEqual(PlotRecordType.Transition, InterpreterExportLoader.GetPlotPickerType(new IntProperty(60, "nStateTransition"), condStructTrue, convExport));

            Assert.AreEqual(PlotRecordType.Conditional, InterpreterExportLoader.GetPlotPickerType(new IntProperty(70, "Conditional"), null, MakeExport("BioWorldInfo")));
            Assert.IsNull(InterpreterExportLoader.GetPlotPickerType(new IntProperty(1, "ObjInstanceVersion"), null, MakeExport("BioSeqAct_PMCheckConditional")));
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
    public void UserBoolIntAndFloatSemanticLabels_PersistOverrideFallbackAndSearchInAssetDbAndPicker()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lex_bool_int_labels_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var events = new List<(MEGame Game, PlotElementType Type, int Id)>();
        void Handler(MEGame g, PlotElementType t, int id) => events.Add((g, t, id));

        PlotDatabases.UserPlotLabelChanged += Handler;
        try
        {
            PlotDatabases.LoadAllUserPlotLabels(tempDir);

            var baseBool = PlotDatabases.Le3PlotDatabase.Bools.Values.First(b => !string.IsNullOrWhiteSpace(b.Path));
            var baseInt = PlotDatabases.Le3PlotDatabase.Ints.Values.First(i => !string.IsNullOrWhiteSpace(i.Path));
            var baseFloat = PlotDatabases.Le3PlotDatabase.Floats.Values.First(f => !string.IsNullOrWhiteSpace(f.Path));

            // Fallback works before setting user label
            Assert.AreEqual(baseBool.Path, PlotDatabases.FindPlotBoolPathByID(baseBool.PlotId, MEGame.LE3));
            Assert.AreEqual(baseInt.Path, PlotDatabases.FindPlotIntPathByID(baseInt.PlotId, MEGame.LE3));
            Assert.AreEqual(baseFloat.Path, PlotDatabases.FindPlotFloatPathByID(baseFloat.PlotId, MEGame.LE3));

            // Set semantic labels without touching any game files
            PlotDatabases.SetUserBoolLabel(baseBool.PlotId, MEGame.LE3, "Squadmate Survived Suicide Mission", tempDir);
            PlotDatabases.SetUserIntLabel(baseInt.PlotId, MEGame.LE3, "Romance Progression Stage", tempDir);
            PlotDatabases.SetUserFloatLabel(baseFloat.PlotId, MEGame.LE3, "Paragon Threshold Ratio", tempDir);

            Assert.HasCount(3, events);
            Assert.AreEqual((MEGame.LE3, PlotElementType.State, baseBool.PlotId), events[0]);
            Assert.AreEqual((MEGame.LE3, PlotElementType.Integer, baseInt.PlotId), events[1]);
            Assert.AreEqual((MEGame.LE3, PlotElementType.Float, baseFloat.PlotId), events[2]);

            // User semantic names take priority across LE3 and ME3
            Assert.AreEqual("Squadmate Survived Suicide Mission", PlotDatabases.FindPlotBoolPathByID(baseBool.PlotId, MEGame.LE3));
            Assert.AreEqual("Squadmate Survived Suicide Mission", PlotDatabases.FindPlotBoolPathByID(baseBool.PlotId, MEGame.ME3));
            Assert.AreEqual("Romance Progression Stage", PlotDatabases.FindPlotIntPathByID(baseInt.PlotId, MEGame.LE3));
            Assert.AreEqual("Paragon Threshold Ratio", PlotDatabases.FindPlotFloatPathByID(baseFloat.PlotId, MEGame.LE3));
            Assert.AreEqual("Squadmate Survived Suicide Mission", PlotDatabases.FindPlotPathFromID(baseBool.PlotId, PlotElementType.State, MEGame.LE3));
            Assert.AreEqual("Romance Progression Stage", PlotDatabases.FindPlotPathFromID(baseInt.PlotId, PlotElementType.Integer, MEGame.LE3));

            // Asset Database PlotRecord + PlotElementFilter search matches semantic name AND BioWare fallback
            var boolRec = new PlotRecord(PlotRecordType.Bool, baseBool.PlotId);
            var intRec = new PlotRecord(PlotRecordType.Int, baseInt.PlotId);
            boolRec.LoadPath(MEGame.LE3);
            intRec.LoadPath(MEGame.LE3);

            var filters = new AssetFilters(new FileListSpecification());
            filters.SetGame(MEGame.LE3);
            filters.SetSearch("suicide mission");
            Assert.IsTrue(filters.PlotElementFilter.Filter(boolRec));
            filters.SetSearch(baseBool.Label);
            Assert.IsTrue(filters.PlotElementFilter.Filter(boolRec));

            filters.SetSearch("progression stage");
            Assert.IsTrue(filters.PlotElementFilter.Filter(intRec));
            filters.SetSearch(baseInt.Label);
            Assert.IsTrue(filters.PlotElementFilter.Filter(intRec));

            // PlotPickerDialog catalog picks up semantic names and BioWare fallback paths for Bools & Ints
            PlotPickerCatalog catalog = PlotPickerDialog.BuildCatalog(MEGame.LE3, new PlotUsageDB());
            PlotPickerEntry pickedBool = catalog.Bools.Single(e => e.ElementID == baseBool.PlotId);
            PlotPickerEntry pickedInt = catalog.Ints.Single(e => e.ElementID == baseInt.PlotId);
            Assert.AreEqual("Squadmate Survived Suicide Mission", pickedBool.DisplayName);
            Assert.AreEqual(baseBool.Path, pickedBool.SecondaryPath);
            Assert.AreEqual("Romance Progression Stage", pickedInt.DisplayName);
            Assert.AreEqual(baseInt.Path, pickedInt.SecondaryPath);

            // Reload from disk and verify persistence
            PlotDatabases.ResetAllUserPlotLabels();
            PlotDatabases.LoadAllUserPlotLabels(tempDir);
            Assert.AreEqual("Squadmate Survived Suicide Mission", PlotDatabases.FindPlotBoolPathByID(baseBool.PlotId, MEGame.LE3));
            Assert.AreEqual("Romance Progression Stage", PlotDatabases.FindPlotIntPathByID(baseInt.PlotId, MEGame.LE3));
            Assert.AreEqual("Paragon Threshold Ratio", PlotDatabases.FindPlotFloatPathByID(baseFloat.PlotId, MEGame.LE3));

            // Clearing reverts to BioWare fallback
            PlotDatabases.SetUserBoolLabel(baseBool.PlotId, MEGame.LE3, "", tempDir);
            PlotDatabases.SetUserIntLabel(baseInt.PlotId, MEGame.LE3, "", tempDir);
            Assert.AreEqual(baseBool.Path, PlotDatabases.FindPlotBoolPathByID(baseBool.PlotId, MEGame.LE3));
            Assert.AreEqual(baseInt.Path, PlotDatabases.FindPlotIntPathByID(baseInt.PlotId, MEGame.LE3));
        }
        finally
        {
            PlotDatabases.UserPlotLabelChanged -= Handler;
            PlotDatabases.ResetAllUserPlotLabels();
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [TestMethod]
    public void PlotFavorites_PersistAcrossReload_FireEvents_AndPopulatePlotRecordAndPickerCatalog()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lex_plot_favs_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var events = new List<(MEGame Game, PlotElementType Type, int Id, bool IsFav)>();
        void Handler(MEGame g, PlotElementType t, int id, bool fav) => events.Add((g, t, id, fav));
        PlotDatabases.UserPlotFavoriteChanged += Handler;

        try
        {
            PlotDatabases.LoadAllUserPlotLabels(tempDir);

            Assert.IsFalse(PlotDatabases.IsPlotFavorite(101, PlotElementType.State, MEGame.LE3));
            Assert.IsTrue(PlotDatabases.TogglePlotFavorite(101, PlotElementType.State, MEGame.LE3, tempDir));
            Assert.IsTrue(PlotDatabases.TogglePlotFavorite(202, PlotElementType.Integer, MEGame.LE3, tempDir));
            Assert.IsTrue(PlotDatabases.TogglePlotFavorite(303, PlotElementType.Float, MEGame.LE3, tempDir));
            Assert.IsTrue(PlotDatabases.TogglePlotFavorite(404, PlotElementType.Transition, MEGame.LE3, tempDir));
            Assert.IsTrue(PlotDatabases.TogglePlotFavorite(505, PlotElementType.Conditional, MEGame.LE3, tempDir));

            // Cross-game isolation
            Assert.IsFalse(PlotDatabases.IsPlotFavorite(101, PlotElementType.State, MEGame.LE2));
            // OT/LE share game number 3
            Assert.IsTrue(PlotDatabases.IsPlotFavorite(101, PlotElementType.Flag, MEGame.ME3));

            Assert.HasCount(5, events);

            // Reload from disk into clean memory
            PlotDatabases.ResetUserPlotFavorites();
            Assert.IsFalse(PlotDatabases.IsPlotFavorite(101, PlotElementType.State, MEGame.LE3));
            PlotDatabases.LoadUserPlotFavorites(tempDir);

            Assert.IsTrue(PlotDatabases.IsPlotFavorite(101, PlotElementType.State, MEGame.LE3));
            Assert.IsTrue(PlotDatabases.IsPlotFavorite(202, PlotElementType.Integer, MEGame.LE3));
            Assert.IsTrue(PlotDatabases.IsPlotFavorite(303, PlotElementType.Float, MEGame.LE3));
            Assert.IsTrue(PlotDatabases.IsPlotFavorite(404, PlotElementType.Transition, MEGame.LE3));
            Assert.IsTrue(PlotDatabases.IsPlotFavorite(505, PlotElementType.Conditional, MEGame.LE3));

            // PlotRecord.LoadPath sets IsFavorite
            var boolRec = new PlotRecord(PlotRecordType.Bool, 101);
            boolRec.LoadPath(MEGame.LE3);
            Assert.IsTrue(boolRec.IsFavorite);

            var nonFavRec = new PlotRecord(PlotRecordType.Bool, 999999);
            nonFavRec.LoadPath(MEGame.LE3);
            Assert.IsFalse(nonFavRec.IsFavorite);

            // PlotPickerDialog.BuildCatalog includes favorited IDs and marks IsFavorite = true
            var plotUsages = new PlotUsageDB
            {
                Bools = [new PlotRecord(PlotRecordType.Bool, 101), new PlotRecord(PlotRecordType.Bool, 102)]
            };
            PlotPickerCatalog catalog = PlotPickerDialog.BuildCatalog(MEGame.LE3, plotUsages);
            PlotPickerEntry favBool = catalog.Bools.FirstOrDefault(e => e.ElementID == 101);
            PlotPickerEntry otherBool = catalog.Bools.FirstOrDefault(e => e.ElementID == 102);
            PlotPickerEntry favInt = catalog.Ints.FirstOrDefault(e => e.ElementID == 202);
            PlotPickerEntry favFloat = catalog.Floats.FirstOrDefault(e => e.ElementID == 303);
            PlotPickerEntry favTrans = catalog.Transitions.FirstOrDefault(e => e.ElementID == 404);
            PlotPickerEntry favCond = catalog.Conditionals.FirstOrDefault(e => e.ElementID == 505);

            Assert.IsNotNull(favBool);
            Assert.IsTrue(favBool.IsFavorite);
            Assert.IsNotNull(otherBool);
            Assert.IsFalse(otherBool.IsFavorite);
            Assert.IsNotNull(favInt);
            Assert.IsTrue(favInt.IsFavorite);
            Assert.IsNotNull(favFloat);
            Assert.IsTrue(favFloat.IsFavorite);
            Assert.IsNotNull(favTrans);
            Assert.IsTrue(favTrans.IsFavorite);
            Assert.IsNotNull(favCond);
            Assert.IsTrue(favCond.IsFavorite);

            // Restricted catalog only loads the allowed plot type
            PlotPickerCatalog boolOnlyCatalog = PlotPickerDialog.BuildCatalog(MEGame.LE3, plotUsages, allowedTypes: [PlotRecordType.Bool]);
            Assert.IsNotEmpty(boolOnlyCatalog.Bools);
            Assert.IsEmpty(boolOnlyCatalog.Ints);
            Assert.IsEmpty(boolOnlyCatalog.Floats);
            Assert.IsEmpty(boolOnlyCatalog.Transitions);
            Assert.IsEmpty(boolOnlyCatalog.Conditionals);

            // Unfavorite persists and updates event log
            Assert.IsFalse(PlotDatabases.TogglePlotFavorite(101, PlotElementType.State, MEGame.LE3, tempDir));
            Assert.IsFalse(PlotDatabases.IsPlotFavorite(101, PlotElementType.State, MEGame.LE3));
            Assert.AreEqual((MEGame.LE3, PlotElementType.State, 101, false), events[^1]);
        }
        finally
        {
            PlotDatabases.UserPlotFavoriteChanged -= Handler;
            PlotDatabases.ResetAllUserPlotLabels();
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [TestMethod]
    public void CustomPlotElements_PersistMergeIntoPlotUsageDbAndAppearInPlotPickerForAllTypes()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lex_custom_plots_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var events = new List<(MEGame Game, PlotElementType Type, int Id, bool Added)>();
        void Handler(MEGame g, PlotElementType t, int id, bool added) => events.Add((g, t, id, added));
        PlotDatabases.UserCustomPlotElementChanged += Handler;

        try
        {
            PlotDatabases.LoadAllUserPlotLabels(tempDir);

            Assert.IsTrue(PlotDatabases.AddUserCustomPlotElement(95001, PlotElementType.State, MEGame.LE3, tempDir));
            Assert.IsTrue(PlotDatabases.AddUserCustomPlotElement(95002, PlotElementType.Integer, MEGame.LE3, tempDir));
            Assert.IsTrue(PlotDatabases.AddUserCustomPlotElement(95003, PlotElementType.Float, MEGame.LE3, tempDir));
            Assert.IsTrue(PlotDatabases.AddUserCustomPlotElement(95004, PlotElementType.Transition, MEGame.LE3, tempDir));
            Assert.IsTrue(PlotDatabases.AddUserCustomPlotElement(95005, PlotElementType.Conditional, MEGame.LE3, tempDir));

            // Duplicate add returns false and does not duplicate
            Assert.IsFalse(PlotDatabases.AddUserCustomPlotElement(95001, PlotElementType.State, MEGame.LE3, tempDir));
            Assert.HasCount(5, events);

            // Optional semantic label works alongside custom plot elements
            PlotDatabases.SetUserBoolLabel(95001, MEGame.LE3, "My Custom Mod Bool", tempDir);

            // Reload from disk into clean memory
            PlotDatabases.ResetUserCustomPlotElements();
            Assert.IsFalse(PlotDatabases.IsUserCustomPlotElement(95001, PlotElementType.State, MEGame.LE3));
            PlotDatabases.LoadUserCustomPlotElements(tempDir);

            Assert.IsTrue(PlotDatabases.IsUserCustomPlotElement(95001, PlotElementType.State, MEGame.LE3));
            Assert.IsTrue(PlotDatabases.IsUserCustomPlotElement(95002, PlotElementType.Integer, MEGame.LE3));
            Assert.IsTrue(PlotDatabases.IsUserCustomPlotElement(95003, PlotElementType.Float, MEGame.LE3));
            Assert.IsTrue(PlotDatabases.IsUserCustomPlotElement(95004, PlotElementType.Transition, MEGame.LE3));
            Assert.IsTrue(PlotDatabases.IsUserCustomPlotElement(95005, PlotElementType.Conditional, MEGame.LE3));
            Assert.IsFalse(PlotDatabases.IsUserCustomPlotElement(95001, PlotElementType.State, MEGame.LE2));

            // PlotUsageDB.LoadPlotPaths automatically merges custom elements in sorted order without duplicates
            var usages = new PlotUsageDB
            {
                Bools = [new PlotRecord(PlotRecordType.Bool, 10), new PlotRecord(PlotRecordType.Bool, 99999)]
            };
            usages.LoadPlotPaths(MEGame.LE3);

            CollectionAssert.AreEqual(new[] { 10, 95001, 99999 }, usages.Bools.Select(r => r.ElementID).ToArray());
            Assert.AreEqual("My Custom Mod Bool", usages.Bools.Single(r => r.ElementID == 95001).Path);
            CollectionAssert.AreEqual(new[] { 95002 }, usages.Ints.Select(r => r.ElementID).ToArray());
            CollectionAssert.AreEqual(new[] { 95003 }, usages.Floats.Select(r => r.ElementID).ToArray());
            CollectionAssert.AreEqual(new[] { 95004 }, usages.Transitions.Select(r => r.ElementID).ToArray());
            CollectionAssert.AreEqual(new[] { 95005 }, usages.Conditionals.Select(r => r.ElementID).ToArray());

            // EnsurePlotRecord inserts in sorted order and reuses existing records
            PlotRecord existing = usages.EnsurePlotRecord(PlotRecordType.Bool, 95001, MEGame.LE3, out bool createdExisting);
            Assert.IsFalse(createdExisting);
            Assert.AreEqual(95001, existing.ElementID);

            PlotRecord inserted = usages.EnsurePlotRecord(PlotRecordType.Bool, 50000, MEGame.LE3, out bool createdNew);
            Assert.IsTrue(createdNew);
            Assert.AreEqual(50000, inserted.ElementID);
            CollectionAssert.AreEqual(new[] { 10, 50000, 95001, 99999 }, usages.Bools.Select(r => r.ElementID).ToArray());

            // PlotPickerDialog.BuildCatalog includes all 5 custom plot element types
            PlotPickerCatalog catalog = PlotPickerDialog.BuildCatalog(MEGame.LE3, new PlotUsageDB());
            Assert.IsTrue(catalog.Bools.Any(e => e.ElementID == 95001 && e.DisplayName == "My Custom Mod Bool"));
            Assert.IsTrue(catalog.Ints.Any(e => e.ElementID == 95002));
            Assert.IsTrue(catalog.Floats.Any(e => e.ElementID == 95003));
            Assert.IsTrue(catalog.Transitions.Any(e => e.ElementID == 95004));
            Assert.IsTrue(catalog.Conditionals.Any(e => e.ElementID == 95005));

            // Remove persists and fires event
            Assert.IsTrue(PlotDatabases.RemoveUserCustomPlotElement(95003, PlotElementType.Float, MEGame.LE3, tempDir));
            Assert.IsFalse(PlotDatabases.IsUserCustomPlotElement(95003, PlotElementType.Float, MEGame.LE3));
            Assert.AreEqual((MEGame.LE3, PlotElementType.Float, 95003, false), events[^1]);
        }
        finally
        {
            PlotDatabases.UserCustomPlotElementChanged -= Handler;
            PlotDatabases.ResetAllUserPlotLabels();
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [TestMethod]
    public void CustomPlotCategories_CreateRenameDeleteToggleAndPersistAcrossReload()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lex_plot_cats_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        int changeEvents = 0;
        void Handler(MEGame _) => changeEvents++;
        PlotDatabases.UserPlotCategoriesChanged += Handler;

        try
        {
            PlotDatabases.LoadAllUserPlotLabels(tempDir);

            // Reserved / empty names rejected
            Assert.IsFalse(PlotDatabases.CreatePlotCategory("", MEGame.LE3, tempDir));
            Assert.IsFalse(PlotDatabases.CreatePlotCategory("Favorites", MEGame.LE3, tempDir));
            Assert.IsFalse(PlotDatabases.CreatePlotCategory("★ Favorites", MEGame.LE3, tempDir));

            Assert.IsTrue(PlotDatabases.CreatePlotCategory("Romance Flags", MEGame.LE3, tempDir));
            Assert.IsFalse(PlotDatabases.CreatePlotCategory("romance flags", MEGame.LE3, tempDir));
            Assert.IsTrue(PlotDatabases.CreatePlotCategory("Cabin Scene", MEGame.LE3, tempDir));

            Assert.IsTrue(PlotDatabases.SetPlotInCategory("Romance Flags", 101, PlotElementType.State, MEGame.LE3, true, tempDir));
            Assert.IsTrue(PlotDatabases.SetPlotInCategory("Romance Flags", 505, PlotElementType.Conditional, MEGame.LE3, true, tempDir));
            Assert.IsTrue(PlotDatabases.SetPlotInCategory("Cabin Scene", 101, PlotElementType.State, MEGame.LE3, true, tempDir));

            CollectionAssert.AreEqual(new[] { "Romance Flags", "Cabin Scene" }, PlotDatabases.GetCategoriesForPlot(101, PlotElementType.State, MEGame.LE3).ToArray());
            Assert.IsFalse(PlotDatabases.IsPlotInCategory("Romance Flags", 101, PlotElementType.State, MEGame.LE2));

            // Rename preserves members
            Assert.IsTrue(PlotDatabases.RenamePlotCategory("Romance Flags", "Romance Arc", MEGame.LE3, tempDir));
            Assert.IsTrue(PlotDatabases.IsPlotInCategory("Romance Arc", 101, PlotElementType.State, MEGame.LE3));
            Assert.IsTrue(PlotDatabases.IsPlotInCategory("Romance Arc", 505, PlotElementType.Conditional, MEGame.LE3));

            // Reload from disk into clean memory
            PlotDatabases.ResetUserPlotCategories();
            Assert.IsEmpty(PlotDatabases.GetPlotCategoryNames(MEGame.LE3));
            PlotDatabases.LoadUserPlotCategories(tempDir);

            CollectionAssert.AreEqual(new[] { "Romance Arc", "Cabin Scene" }, PlotDatabases.GetPlotCategoryNames(MEGame.LE3).ToArray());
            CollectionAssert.AreEqual(new[] { 101 }, PlotDatabases.GetPlotCategoryIDs("Romance Arc", PlotElementType.State, MEGame.LE3).ToArray());
            CollectionAssert.AreEqual(new[] { 505 }, PlotDatabases.GetPlotCategoryIDs("Romance Arc", PlotElementType.Conditional, MEGame.LE3).ToArray());

            // Toggle removal and delete category
            Assert.IsFalse(PlotDatabases.TogglePlotInCategory("Romance Arc", 101, PlotElementType.State, MEGame.LE3, tempDir));
            Assert.IsFalse(PlotDatabases.IsPlotInCategory("Romance Arc", 101, PlotElementType.State, MEGame.LE3));
            Assert.IsTrue(PlotDatabases.DeletePlotCategory("Cabin Scene", MEGame.LE3, tempDir));
            CollectionAssert.AreEqual(new[] { "Romance Arc" }, PlotDatabases.GetPlotCategoryNames(MEGame.LE3).ToArray());
            Assert.IsGreaterThan(0, changeEvents);
        }
        finally
        {
            PlotDatabases.UserPlotCategoriesChanged -= Handler;
            PlotDatabases.ResetAllUserPlotLabels();
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [TestMethod]
    public void PlotExcelExporter_WritesSeparateBioWareAndSemanticColumnsPlusCategorySheets()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lex_plot_xlsx_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string xlsxPath = Path.Combine(tempDir, "LE3_PlotElements.xlsx");

        try
        {
            PlotDatabases.LoadAllUserPlotLabels(tempDir);

            PlotBool baseBool = PlotDatabases.Le3PlotDatabase.Bools.Values.First(b => !string.IsNullOrWhiteSpace(b.Path));
            PlotConditional baseCond = PlotDatabases.Le3PlotDatabase.Conditionals.Values.First(c => !string.IsNullOrWhiteSpace(c.Path));

            PlotDatabases.SetUserBoolLabel(baseBool.PlotId, MEGame.LE3, "User Friendly Bool Name", tempDir);
            PlotDatabases.SetUserConditionalLabel(baseCond.PlotId, MEGame.LE3, "User Friendly Conditional Name", tempDir);
            PlotDatabases.SetPlotFavorite(baseBool.PlotId, PlotElementType.State, MEGame.LE3, true, tempDir);
            PlotDatabases.AddUserCustomPlotElement(98765, PlotElementType.Integer, MEGame.LE3, tempDir);
            PlotDatabases.SetUserIntLabel(98765, MEGame.LE3, "Custom Mod Counter", tempDir);
            PlotDatabases.CreatePlotCategory("Romance / Cabin: Arc", MEGame.LE3, tempDir);
            PlotDatabases.SetPlotInCategory("Romance / Cabin: Arc", baseBool.PlotId, PlotElementType.State, MEGame.LE3, true, tempDir);
            PlotDatabases.SetPlotInCategory("Romance / Cabin: Arc", 98765, PlotElementType.Integer, MEGame.LE3, true, tempDir);

            var plotUsages = new PlotUsageDB
            {
                Bools =
                [
                    new PlotRecord(PlotRecordType.Bool, baseBool.PlotId)
                    {
                        Usages =
                        [
                            new PlotUsage(0, 1, false, PlotUsageContext.Sequence),
                            new PlotUsage(1, 2, false, PlotUsageContext.Dialogue)
                        ]
                    }
                ]
            };

            AssetDBPlotExcelExportResult result = AssetDBPlotExcelExporter.ExportToExcel(xlsxPath, MEGame.LE3, plotUsages);

            Assert.IsTrue(File.Exists(xlsxPath));
            Assert.AreEqual(1, result.CustomCategorySheetCount);
            Assert.IsGreaterThan(0, result.BoolCount);
            Assert.AreEqual(1, result.FavoriteCount);

            using var workbook = new XLWorkbook(xlsxPath);
            Assert.IsTrue(workbook.Worksheets.Contains("All Plot Elements"));
            Assert.IsTrue(workbook.Worksheets.Contains("Bools"));
            Assert.IsTrue(workbook.Worksheets.Contains("Ints"));
            Assert.IsTrue(workbook.Worksheets.Contains("Floats"));
            Assert.IsTrue(workbook.Worksheets.Contains("Transitions"));
            Assert.IsTrue(workbook.Worksheets.Contains("Conditionals"));
            Assert.IsTrue(workbook.Worksheets.Contains("Favorites"));
            Assert.IsTrue(workbook.Worksheets.Contains("Romance _ Cabin_ Arc"));

            // Verify Bools sheet has BioWare / Plot DB Name and User Semantic Name as separate columns
            IXLWorksheet boolsSheet = workbook.Worksheet("Bools");
            Assert.AreEqual("ID", boolsSheet.Cell(1, 1).GetString());
            Assert.AreEqual("BioWare / Plot DB Name", boolsSheet.Cell(1, 2).GetString());
            Assert.AreEqual("User Semantic Name", boolsSheet.Cell(1, 3).GetString());
            Assert.AreEqual("Favorite", boolsSheet.Cell(1, 4).GetString());
            Assert.AreEqual("Categories", boolsSheet.Cell(1, 5).GetString());
            Assert.AreEqual("Usages", boolsSheet.Cell(1, 6).GetString());
            Assert.AreEqual("Custom Added", boolsSheet.Cell(1, 7).GetString());

            IXLRow boolRow = boolsSheet.RowsUsed().Skip(1).First(r => r.Cell(1).GetValue<int>() == baseBool.PlotId);
            Assert.AreEqual(baseBool.Path, boolRow.Cell(2).GetString());
            Assert.AreEqual("User Friendly Bool Name", boolRow.Cell(3).GetString());
            Assert.AreEqual("Yes", boolRow.Cell(4).GetString());
            Assert.AreEqual("Romance / Cabin: Arc", boolRow.Cell(5).GetString());
            Assert.AreEqual(2, boolRow.Cell(6).GetValue<int>());

            // Verify Conditionals sheet keeps BioWare and User Semantic separate too
            IXLWorksheet condsSheet = workbook.Worksheet("Conditionals");
            IXLRow condRow = condsSheet.RowsUsed().Skip(1).First(r => r.Cell(1).GetValue<int>() == baseCond.PlotId);
            Assert.AreEqual(baseCond.Path, condRow.Cell(2).GetString());
            Assert.AreEqual("User Friendly Conditional Name", condRow.Cell(3).GetString());

            // Verify custom category sheet contains both members with Type column
            IXLWorksheet catSheet = workbook.Worksheet("Romance _ Cabin_ Arc");
            Assert.AreEqual("Type", catSheet.Cell(1, 1).GetString());
            Assert.AreEqual("ID", catSheet.Cell(1, 2).GetString());
            Assert.AreEqual("BioWare / Plot DB Name", catSheet.Cell(1, 3).GetString());
            Assert.AreEqual("User Semantic Name", catSheet.Cell(1, 4).GetString());
            List<IXLRow> catRows = catSheet.RowsUsed().Skip(1).ToList();
            Assert.HasCount(2, catRows);
            Assert.IsTrue(catRows.Any(r => r.Cell(1).GetString() == "Bool" && r.Cell(2).GetValue<int>() == baseBool.PlotId));
            Assert.IsTrue(catRows.Any(r => r.Cell(1).GetString() == "Int" && r.Cell(2).GetValue<int>() == 98765 && r.Cell(4).GetString() == "Custom Mod Counter" && r.Cell(8).GetString() == "Yes"));
        }
        finally
        {
            PlotDatabases.ResetAllUserPlotLabels();
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [TestMethod]
    public void PlotIdRangeParsingAndBatchAdd_SupportsInclusiveRangesAcrossStores()
    {
        // Single ID
        Assert.IsTrue(AssetDatabaseWindow.TryParsePlotIdRange("350", "", out int s, out int e, out string err));
        Assert.AreEqual(350, s);
        Assert.AreEqual(350, e);
        Assert.IsNull(err);

        // Two-box range: 350 to 360
        Assert.IsTrue(AssetDatabaseWindow.TryParsePlotIdRange("350", "360", out s, out e, out _));
        Assert.AreEqual(350, s);
        Assert.AreEqual(360, e);

        // Inline range syntaxes
        Assert.IsTrue(AssetDatabaseWindow.TryParsePlotIdRange("350-360", "", out s, out e, out _));
        Assert.AreEqual(350, s);
        Assert.AreEqual(360, e);

        Assert.IsTrue(AssetDatabaseWindow.TryParsePlotIdRange("350..360", "", out s, out e, out _));
        Assert.AreEqual(350, s);
        Assert.AreEqual(360, e);

        Assert.IsTrue(AssetDatabaseWindow.TryParsePlotIdRange("350 to 360", "", out s, out e, out _));
        Assert.AreEqual(350, s);
        Assert.AreEqual(360, e);

        // Invalid inputs
        Assert.IsFalse(AssetDatabaseWindow.TryParsePlotIdRange("360", "350", out _, out _, out _));
        Assert.IsFalse(AssetDatabaseWindow.TryParsePlotIdRange("-5", "", out _, out _, out _));
        Assert.IsFalse(AssetDatabaseWindow.TryParsePlotIdRange("350-360", "370", out _, out _, out _));
        Assert.IsFalse(AssetDatabaseWindow.TryParsePlotIdRange("0", "20000", out _, out _, out _));

        // Label formatting
        Assert.AreEqual("MyFlag", AssetDatabaseWindow.FormatLabelForPlotId("MyFlag", 350, isRange: false));
        Assert.AreEqual("MyFlag 350", AssetDatabaseWindow.FormatLabelForPlotId("MyFlag", 350, isRange: true));
        Assert.AreEqual("Quest_350_Done", AssetDatabaseWindow.FormatLabelForPlotId("Quest_{id}_Done", 350, isRange: true));

        // Batch add 350..360 across PlotDatabases + PlotUsageDB
        string tempDir = Path.Combine(Path.GetTempPath(), $"lex_plot_range_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            PlotDatabases.LoadAllUserPlotLabels(tempDir);
            int[] rangeIds = Enumerable.Range(350, 11).ToArray();

            Assert.AreEqual(11, PlotDatabases.AddUserCustomPlotElements(rangeIds, PlotElementType.State, MEGame.LE3, tempDir));
            Assert.AreEqual(0, PlotDatabases.AddUserCustomPlotElements(rangeIds, PlotElementType.State, MEGame.LE3, tempDir));
            Assert.AreEqual(11, PlotDatabases.SetPlotFavorites(rangeIds, PlotElementType.State, MEGame.LE3, true, tempDir));
            Assert.IsTrue(PlotDatabases.CreatePlotCategory("Range Batch", MEGame.LE3, tempDir));
            Assert.AreEqual(11, PlotDatabases.SetPlotsInCategory("Range Batch", rangeIds, PlotElementType.State, MEGame.LE3, true, tempDir));

            var usages = new PlotUsageDB
            {
                Bools = [new PlotRecord(PlotRecordType.Bool, 355)]
            };
            Assert.AreEqual(10, usages.EnsurePlotRecords(PlotRecordType.Bool, rangeIds, MEGame.LE3));
            CollectionAssert.AreEqual(rangeIds, usages.Bools.Select(r => r.ElementID).ToArray());

            // Verify persistence across reload
            PlotDatabases.ResetAllUserPlotLabels();
            PlotDatabases.LoadAllUserPlotLabels(tempDir);
            CollectionAssert.AreEqual(rangeIds, PlotDatabases.GetUserCustomPlotElementIDs(PlotElementType.State, MEGame.LE3).ToArray());
            CollectionAssert.AreEqual(rangeIds, PlotDatabases.GetFavoritePlotIDs(PlotElementType.State, MEGame.LE3).ToArray());
            CollectionAssert.AreEqual(rangeIds, PlotDatabases.GetPlotCategoryIDs("Range Batch", PlotElementType.State, MEGame.LE3).ToArray());
        }
        finally
        {
            PlotDatabases.ResetAllUserPlotLabels();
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
