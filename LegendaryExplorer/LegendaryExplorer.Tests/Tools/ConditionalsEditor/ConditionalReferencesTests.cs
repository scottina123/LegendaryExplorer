using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.SharedUI.Controls;
using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorer.Tools.ConditionalsEditor;
using LegendaryExplorer.UserControls.SharedToolControls;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.Tools.ConditionalsEditor;

[TestClass]
public class ConditionalReferencesTests
{
    [TestCleanup]
    public void Cleanup()
    {
        PlotReferencesStore.ClearCache();
    }

    [TestMethod]
    public void BuildFromAssetDB_MapsAllConditionalUsageContextsAndFiltersCorrectly()
    {
        var db = new AssetDB
        {
            Game = MEGame.LE3,
            ContentDir = ["BIOGame", "DLC_MOD_MyMod", "DLC_EXP_Pack003"],
            FileList =
            [
                new FileNameDirKeyPair("BioD_Nor_100Cabin.pcc", 0),
                new FileNameDirKeyPair("BioD_CitHub_Dock.pcc", 1),
                new FileNameDirKeyPair("SFXGame.pcc", 2)
            ]
        };

        var condRecord = new PlotRecord(PlotRecordType.Conditional, 2592)
        {
            BaseUsage = new PlotUsage(0, 2592, false, PlotUsageContext.CndFile, 2592),
            Usages =
            [
                new PlotUsage(0, 412, false, PlotUsageContext.Sequence),
                new PlotUsage(1, 88, true, PlotUsageContext.Dialogue, 543210),
                new PlotUsage(1, 89, true, PlotUsageContext.Dialogue, -1),
                new PlotUsage(2, 1200, false, PlotUsageContext.Quest, 77)
            ]
        };
        db.PlotUsages.Conditionals.Add(condRecord);

        var timestamp = new DateTime(2026, 12, 13, 12, 0, 0, DateTimeKind.Utc);
        PlotReferencesSnapshot snapshot = PlotReferencesSnapshot.BuildFromAssetDB(db, MEGame.LE3, timestamp);

        Assert.AreEqual(MEGame.LE3, snapshot.Game);
        Assert.AreEqual(timestamp, snapshot.DatabaseWriteTimeUtc);
        Assert.IsEmpty(snapshot.GetReferences(PlotRecordType.Conditional, 999999));

        IReadOnlyList<PlotReferenceItem> refs = snapshot.GetReferences(PlotRecordType.Conditional, 2592);
        Assert.HasCount(4, refs);

        // Sequence usage
        Assert.AreEqual("BioD_Nor_100Cabin.pcc", refs[0].FileName);
        Assert.AreEqual("BIOGame", refs[0].ContentDir);
        Assert.AreEqual(412, refs[0].UIndex);
        Assert.AreEqual("SeqEd", refs[0].Tool);
        Assert.AreEqual("Sequence Editor", refs[0].ToolDisplayName);
        Assert.AreEqual("Open in Sequence Editor", refs[0].OpenDefaultHeader);
        Assert.IsTrue(refs[0].CanOpenInPackageEditor);
        Assert.IsFalse(refs[0].IsMod);
        Assert.AreEqual("Sequence", refs[0].SecondaryLine);

        // Dialogue usage with positive StrRef + mod flag
        Assert.AreEqual("BioD_CitHub_Dock.pcc", refs[1].FileName);
        Assert.AreEqual("DLC_MOD_MyMod", refs[1].ContentDir);
        Assert.AreEqual("DlgEd", refs[1].Tool);
        Assert.IsTrue(refs[1].IsMod);
        Assert.AreEqual("Dialogue - StrRef 543210", refs[1].SecondaryLine);

        // Dialogue usage with -1 StrRef omits "-1"
        Assert.AreEqual("Dialogue", refs[2].SecondaryLine);

        // Quest usage
        Assert.AreEqual("SFXGame.pcc", refs[3].FileName);
        Assert.AreEqual("PlotEd", refs[3].Tool);
        Assert.AreEqual("Quest 77", refs[3].SecondaryLine);

        // Filtering
        Assert.IsTrue(refs[0].MatchesFilter("Cabin"));
        Assert.IsTrue(refs[0].MatchesFilter("Sequence"));
        Assert.IsFalse(refs[0].MatchesFilter("mod"));
        Assert.IsTrue(refs[1].MatchesFilter("mod"));
        Assert.IsTrue(refs[1].MatchesFilter("543210"));
        Assert.IsTrue(refs[3].MatchesFilter("Plot Editor"));
    }

    [TestMethod]
    public void ResolveFilePath_FindsBasegameAndDlcFiles()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"lex_cnd_refs_{Guid.NewGuid():N}");
        try
        {
            string baseFile = Path.Combine(tempRoot, "BIOGame", "CookedPCConsole", "BioD_Nor_100Cabin.pcc");
            string modFile = Path.Combine(tempRoot, "BIOGame", "DLC", "DLC_MOD_Test", "CookedPCConsole", "BioD_Mod_Test.pcc");
            Directory.CreateDirectory(Path.GetDirectoryName(baseFile)!);
            Directory.CreateDirectory(Path.GetDirectoryName(modFile)!);
            File.WriteAllBytes(baseFile, [1, 2, 3]);
            File.WriteAllBytes(modFile, [4, 5, 6]);

            string resolvedBase = PlotReferenceLauncher.ResolveFilePath(
                MEGame.LE3,
                "BioD_Nor_100Cabin.pcc",
                "BIOGame",
                out string baseErr,
                _ => tempRoot);
            Assert.IsNull(baseErr);
            Assert.IsTrue(string.Equals(baseFile, resolvedBase, StringComparison.OrdinalIgnoreCase), $"Expected '{baseFile}', got '{resolvedBase}'.");

            string resolvedMod = PlotReferenceLauncher.ResolveFilePath(
                MEGame.LE3,
                "BioD_Mod_Test.pcc",
                "DLC_MOD_Test",
                out string modErr,
                _ => tempRoot);
            Assert.IsNull(modErr);
            Assert.IsTrue(string.Equals(modFile, resolvedMod, StringComparison.OrdinalIgnoreCase), $"Expected '{modFile}', got '{resolvedMod}'.");

            string missing = PlotReferenceLauncher.ResolveFilePath(
                MEGame.LE3,
                "Missing.pcc",
                "BIOGame",
                out string missingErr,
                _ => tempRoot);
            Assert.IsNull(missing);
            Assert.IsNotNull(missingErr);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [STATestMethod]
    public void ConditionalsEditorWindow_ReferencesPaneLoadsFiltersAndTogglesCleanly()
    {
        typeof(Application).GetField("_resourceAssembly", BindingFlags.Static | BindingFlags.NonPublic)!
            .SetValue(null, typeof(ConditionalsEditorWindow).Assembly);
        if (Application.Current == null)
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources = (ResourceDictionary)Application.LoadComponent(
                new Uri("/LegendaryExplorer;component/AppResources.xaml", UriKind.Relative));
        }

        bool originalShowReferencesSetting = Settings.ConditionalsEditor_ShowReferencesPane;
        Settings.ConditionalsEditor_ShowReferencesPane = false;
        var window = new ConditionalsEditorWindow
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            Left = -10000,
            Top = -10000
        };
        try
        {
            var pane = window.FindName("ReferencesPane") as Border;
            var splitter = window.FindName("ReferencesPaneSplitter") as GridSplitter;
            var listBox = window.FindName("ReferencesListBox") as ListBoxScroll;
            var filterBox = window.FindName("ReferencesFilterTextBox") as WatermarkTextBox;
            var toggleButton = window.FindName("ReferencesPaneToggleButton") as ToggleButton;

            Assert.IsNotNull(pane);
            Assert.IsNotNull(splitter);
            Assert.IsNotNull(listBox);
            Assert.IsNotNull(filterBox);
            Assert.IsNotNull(toggleButton);

            // Collapsed by default even after a file is loaded until the user chooses to expand it
            Assert.IsFalse(window.ShowReferencesPane);
            Assert.AreEqual(Visibility.Collapsed, pane.Visibility);

            // Load an in-memory CNDFile and select a conditional
            var condEntry1 = new CNDFile.ConditionalEntry { ID = 2592, Data = ME3ConditionalsCompiler.Compile("Bool false") };
            var condEntry2 = new CNDFile.ConditionalEntry { ID = 9999, Data = ME3ConditionalsCompiler.Compile("Bool true") };
            window.File = new CNDFile { ConditionalEntries = [condEntry1, condEntry2] };
            Assert.AreEqual(Visibility.Collapsed, pane.Visibility);
            Assert.AreEqual(Visibility.Collapsed, splitter.Visibility);

            // User expands the References pane
            window.ShowReferencesPane = true;
            Assert.AreEqual(Visibility.Visible, pane.Visibility);
            Assert.AreEqual(Visibility.Visible, splitter.Visibility);

            var entry1 = new ConditionalsEditorWindow.CondListEntry(condEntry1);
            var entry2 = new ConditionalsEditorWindow.CondListEntry(condEntry2);
            window.Conditionals.Add(entry1);
            window.Conditionals.Add(entry2);
            window.SelectedCond = entry1;

            // Populate a snapshot directly
            var db = new AssetDB
            {
                Game = MEGame.LE3,
                ContentDir = ["BIOGame", "DLC_MOD_Example"],
                FileList =
                [
                    new FileNameDirKeyPair("BioD_Nor_100Cabin.pcc", 0),
                    new FileNameDirKeyPair("BioD_Mod_Talk.pcc", 1)
                ]
            };
            db.PlotUsages.Conditionals.Add(new PlotRecord(PlotRecordType.Conditional, 2592)
            {
                Usages =
                [
                    new PlotUsage(0, 100, false, PlotUsageContext.Sequence),
                    new PlotUsage(1, 200, true, PlotUsageContext.Dialogue, 12345)
                ]
            });

            PlotReferencesSnapshot snapshot = PlotReferencesSnapshot.BuildFromAssetDB(db, MEGame.LE3, DateTime.UtcNow);
            window.ApplyReferencesLoadResult(new PlotReferencesLoadResult(MEGame.LE3, snapshot, null, false));

            Assert.HasCount(2, window.FilteredCondReferences);
            Assert.AreEqual("References (2)", window.ReferencesToggleText);
            Assert.AreEqual("References (2)", window.ReferencesHeaderText);
            Assert.IsFalse(window.HasReferencesStatusMessage);

            // Filter narrows visible results and updates header
            window.ReferencesFilterText = "Dialogue";
            Assert.HasCount(1, window.FilteredCondReferences);
            Assert.AreEqual("BioD_Mod_Talk.pcc", window.FilteredCondReferences[0].FileName);
            Assert.AreEqual("References (1 / 2)", window.ReferencesHeaderText);
            Assert.AreEqual("References (2)", window.ReferencesToggleText);

            // Non-matching filter shows status message
            window.ReferencesFilterText = "no_such_match";
            Assert.IsEmpty(window.FilteredCondReferences);
            Assert.IsTrue(window.HasReferencesStatusMessage);

            // Switching to a conditional with no references shows empty state
            window.ReferencesFilterText = string.Empty;
            window.SelectedCond = entry2;
            Assert.IsEmpty(window.FilteredCondReferences);
            Assert.AreEqual("References (0)", window.ReferencesToggleText);
            Assert.IsTrue(window.HasReferencesStatusMessage);
            Assert.IsFalse(window.ShowOpenAssetDatabaseAction);

            // Missing DB result shows status message + Open Asset Database button
            window.ApplyReferencesLoadResult(new PlotReferencesLoadResult(
                MEGame.LE3,
                null,
                "No LE3 Asset Database found.",
                IsDatabaseMissingOrOutdated: true));
            Assert.IsTrue(window.HasReferencesStatusMessage);
            Assert.IsTrue(window.ShowOpenAssetDatabaseAction);

            // Collapsing hides pane and splitter
            window.ShowReferencesPane = false;
            Assert.AreEqual(Visibility.Collapsed, pane.Visibility);
            Assert.AreEqual(Visibility.Collapsed, splitter.Visibility);

            // Restores remembered expanded setting on new windows
            Settings.ConditionalsEditor_ShowReferencesPane = true;
            var restoredWindow = new ConditionalsEditorWindow
            {
                ShowActivated = false,
                ShowInTaskbar = false,
                Left = -10000,
                Top = -10000
            };
            try
            {
                Assert.IsTrue(restoredWindow.ShowReferencesPane);
                restoredWindow.File = new CNDFile { ConditionalEntries = [condEntry1] };
                var restoredPane = restoredWindow.FindName("ReferencesPane") as Border;
                Assert.IsNotNull(restoredPane);
                Assert.AreEqual(Visibility.Visible, restoredPane.Visibility);
            }
            finally
            {
                restoredWindow.Close();
            }
        }
        finally
        {
            Settings.ConditionalsEditor_ShowReferencesPane = originalShowReferencesSetting;
            window.Close();
        }
    }

    [STATestMethod]
    public void ConditionalsEditorWindow_LeftColumnFilterAndAddButtonWorkForNumberBiowareAndSemanticName()
    {
        typeof(Application).GetField("_resourceAssembly", BindingFlags.Static | BindingFlags.NonPublic)!
            .SetValue(null, typeof(ConditionalsEditorWindow).Assembly);
        if (Application.Current == null)
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources = (ResourceDictionary)Application.LoadComponent(
                new Uri("/LegendaryExplorer;component/AppResources.xaml", UriKind.Relative));
        }

        var window = new ConditionalsEditorWindow
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            Left = -10000,
            Top = -10000
        };
        try
        {
            var filterBox = window.FindName("ConditionalsFilterTextBox") as WatermarkTextBox;
            var idCheck = window.FindName("FilterConditionalIdCheckBox") as CheckBox;
            var biowareCheck = window.FindName("FilterBiowareNameCheckBox") as CheckBox;
            var semanticCheck = window.FindName("FilterSemanticNameCheckBox") as CheckBox;
            var addButton = window.FindName("AddNewConditionalButton") as Button;
            var recentsControl = window.FindName("RecentsController") as RecentsControl;
            var editorLayoutGrid = window.FindName("EditorLayoutGrid") as Grid;

            Assert.IsNotNull(filterBox);
            Assert.IsNotNull(idCheck);
            Assert.IsNotNull(biowareCheck);
            Assert.IsNotNull(semanticCheck);
            Assert.IsNotNull(addButton);
            Assert.IsNotNull(recentsControl);
            Assert.IsNotNull(editorLayoutGrid);
            Assert.AreSame(window.AddBlankCommand, addButton.Command);
            CollectionAssert.AreEqual(new[] { "PCC", "Misc", "Pinned" },
                recentsControl.VisibleRecentGroups.Select(group => group.Header).ToArray());

            // Before loading a file, Recents is visible and the editor grid (including its splitter) is collapsed
            Assert.AreEqual(Visibility.Visible, recentsControl.Visibility);
            Assert.AreEqual(Visibility.Collapsed, editorLayoutGrid.Visibility);

            var entry1 = new ConditionalsEditorWindow.CondListEntry(new CNDFile.ConditionalEntry { ID = 1241, Data = ME3ConditionalsCompiler.Compile("Bool false") });
            entry1.ApplyPlotLabelInfo(new ConditionalLabelInfo("Mordin Alive Custom", "LE3.End_Game.Mordin_is_present"));

            var entry2 = new ConditionalsEditorWindow.CondListEntry(new CNDFile.ConditionalEntry { ID = 16120, Data = ME3ConditionalsCompiler.Compile("Bool true") });
            entry2.ApplyPlotLabelInfo(new ConditionalLabelInfo(null, "LE3.Global.Garrus_Recruited"));

            var entry3 = new ConditionalsEditorWindow.CondListEntry(new CNDFile.ConditionalEntry { ID = 16121, Data = ME3ConditionalsCompiler.Compile("Bool true") });
            entry3.ApplyPlotLabelInfo(new ConditionalLabelInfo("Custom Only Label", null));

            window.File = new CNDFile { ConditionalEntries = [entry1.Conditional, entry2.Conditional, entry3.Conditional] };

            // After loading a file, Recents must actually collapse so it never bleeds behind the left column
            Assert.AreEqual(Visibility.Collapsed, recentsControl.Visibility);
            Assert.AreEqual(Visibility.Visible, editorLayoutGrid.Visibility);
            window.Conditionals.Add(entry1);
            window.Conditionals.Add(entry2);
            window.Conditionals.Add(entry3);

            var view = CollectionViewSource.GetDefaultView(window.Conditionals);

            // Filter by conditional number only
            window.FilterConditionalIds = true;
            window.FilterBiowareNames = false;
            window.FilterSemanticNames = false;
            window.ConditionalsFilterText = "1612";
            List<ConditionalsEditorWindow.CondListEntry> visible = view.Cast<ConditionalsEditorWindow.CondListEntry>().ToList();
            Assert.HasCount(2, visible);
            Assert.IsTrue(visible.Contains(entry2) && visible.Contains(entry3));

            // Filter by BioWare name only (matches FallbackPlotPath even when overridden by a semantic label)
            window.FilterConditionalIds = false;
            window.FilterBiowareNames = true;
            window.FilterSemanticNames = false;
            window.ConditionalsFilterText = "Mordin_is_present";
            visible = view.Cast<ConditionalsEditorWindow.CondListEntry>().ToList();
            Assert.HasCount(1, visible);
            Assert.AreSame(entry1, visible[0]);

            // BioWare-only filter does not match semantic-only label
            window.ConditionalsFilterText = "Mordin Alive Custom";
            Assert.IsEmpty(view.Cast<ConditionalsEditorWindow.CondListEntry>().ToList());

            // Filter by Semantic name only
            window.FilterConditionalIds = false;
            window.FilterBiowareNames = false;
            window.FilterSemanticNames = true;
            window.ConditionalsFilterText = "Custom";
            visible = view.Cast<ConditionalsEditorWindow.CondListEntry>().ToList();
            Assert.HasCount(2, visible);
            Assert.IsTrue(visible.Contains(entry1) && visible.Contains(entry3));

            // Clear filter restores all 3 entries
            window.ClearConditionalsFilterCommand.Execute(null);
            Assert.IsFalse(window.HasConditionalsFilterText);
            Assert.HasCount(3, view.Cast<ConditionalsEditorWindow.CondListEntry>().ToList());
        }
        finally
        {
            window.Close();
        }
    }
}
