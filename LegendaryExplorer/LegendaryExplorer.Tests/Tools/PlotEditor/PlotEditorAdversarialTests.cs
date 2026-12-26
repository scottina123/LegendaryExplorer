using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows;
using Gammtek.Conduit.MassEffect3.SFXGame.CodexMap;
using Gammtek.Conduit.MassEffect3.SFXGame.QuestMap;
using Gammtek.Conduit.MassEffect3.SFXGame.StateEventMap;
using LegendaryExplorer.Tools.PlotEditor;
using LegendaryExplorerCore.Packages;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.Tools.PlotEditor;

[TestClass]
public class PlotEditorAdversarialTests
{
    private static void InitializeApplicationResources()
    {
        typeof(Application).GetField("_resourceAssembly", BindingFlags.Static | BindingFlags.NonPublic)!
            .SetValue(null, typeof(PlotEditorWindow).Assembly);
        if (Application.Current == null)
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources = (ResourceDictionary)Application.LoadComponent(
                new Uri("/LegendaryExplorer;component/AppResources.xaml", UriKind.Relative));
        }
    }

    [TestMethod]
    public void CodexEntryAndPageCopyConstructorsPreserveAllFields()
    {
        var original = new BioCodexPage(
            title: 100,
            description: 200,
            section: 3,
            textureIndex: 4,
            priority: 5,
            codexSound: 678,
            codexSoundString: "VO_Codex_Test",
            instanceVersion: 3)
        {
            IsLE1 = true,
            TitleAsString = "Test Page"
        };

        Assert.AreEqual(678, original.CodexSound);
        Assert.AreEqual("VO_Codex_Test", original.CodexSoundString);

        var copy = new BioCodexPage(original);
        Assert.AreEqual(original.Title, copy.Title);
        Assert.AreEqual(original.Description, copy.Description);
        Assert.AreEqual(original.Section, copy.Section);
        Assert.AreEqual(original.TextureIndex, copy.TextureIndex);
        Assert.AreEqual(original.Priority, copy.Priority);
        Assert.AreEqual(original.CodexSound, copy.CodexSound);
        Assert.AreEqual(original.CodexSoundString, copy.CodexSoundString);
        Assert.AreEqual(original.InstanceVersion, copy.InstanceVersion);
        Assert.AreEqual(original.IsLE1, copy.IsLE1);
        Assert.AreEqual(original.TitleAsString, copy.TitleAsString);
    }

    [TestMethod]
    public void SubstateCopyConstructorDeepCopiesSiblingIndices()
    {
        var original = new BioStateEventElementSubstate(globalBool: 10, siblingIndices: [1, 2, 3]);
        var copy = new BioStateEventElementSubstate(original);

        copy.SiblingIndices.Add(4);

        CollectionAssert.AreEqual(new[] { 1, 2, 3 }, original.SiblingIndices.ToArray());
        CollectionAssert.AreEqual(new[] { 1, 2, 3, 4 }, copy.SiblingIndices.ToArray());
    }

    [TestMethod]
    public void LocalStateEventElementsDefaultObjectTypeToZero()
    {
        Assert.AreEqual(BioStateEventElementLocal.DefaultObjectType, new BioStateEventElementLocalBool().ObjectType);
        Assert.AreEqual(BioStateEventElementLocal.DefaultObjectType, new BioStateEventElementLocalFloat().ObjectType);
        Assert.AreEqual(BioStateEventElementLocal.DefaultObjectType, new BioStateEventElementLocalInt().ObjectType);
    }

    [TestMethod]
    public void BinaryBioQuestMapHandlesNullWaypointTagAndLeavesStreamOpen()
    {
        var quest = new BioQuest();
        quest.Tasks.Add(new BioQuestTask { WaypointTag = null });
        var map = new BinaryBioQuestMap(new Dictionary<int, BioQuest> { [1] = quest });

        using var ms = new MemoryStream();
        map.Save(ms);
        Assert.IsTrue(ms.CanRead, "Save(Stream) must not dispose caller stream.");

        ms.Position = 0;
        BioQuestMap reloaded = BinaryBioQuestMap.Load(ms);
        Assert.IsTrue(ms.CanRead, "Load(Stream) must not dispose caller stream.");
        Assert.AreEqual(string.Empty, reloaded.Quests[1].Tasks[0].WaypointTag);
    }

    [TestMethod]
    public void BinaryBioCodexMapLeavesStreamOpenAndSupportsLatin1()
    {
        var page = new BioCodexPage(title: 1, description: 2, section: 1, codexSoundString: "caf\u00e9", instanceVersion: 2);
        var map = new BinaryBioCodexMap(
            new Dictionary<int, BioCodexSection>(),
            new Dictionary<int, BioCodexPage> { [10] = page });

        using var ms = new MemoryStream();
        map.Save(ms, Encoding.Latin1);
        Assert.IsTrue(ms.CanRead);

        ms.Position = 0;
        BioCodexMap reloaded = BinaryBioCodexMap.Load(ms, Encoding.Latin1);
        Assert.IsTrue(ms.CanRead);
        Assert.AreEqual("caf\u00e9", reloaded.Pages[10].CodexSoundString);
    }

    [TestMethod]
    public void TypeConverterConvertBackChecksSourceType()
    {
        var converter = new LegendaryExplorer.Tools.PlotEditor.TypeConverter(sourceType: null, targetType: typeof(int));
        Assert.ThrowsExactly<InvalidOperationException>(() => converter.ConvertBack(1, typeof(bool), null, null));
    }

    [STATestMethod]
    public void QuestMapViewRemoveAndMoveEdgeCasesDoNotCrashOrKeepStaleSelection()
    {
        InitializeApplicationResources();
        var view = new QuestMapView();

        var quest1 = new BioQuest();
        quest1.Goals.Add(new BioQuestGoal(name: 100));
        quest1.Tasks.Add(new BioQuestTask(name: 200, plotItemIndices: [5]));
        view.AddQuest(1, quest1);

        // Removing out-of-range index == Count must not throw
        view.SelectedQuestTask = quest1.Tasks[0];
        view.RemoveQuestTaskPlotItemIndex(1);
        Assert.HasCount(1, quest1.Tasks[0].PlotItemIndices);

        // Removing the only task when the quest still has goals must not crash and must clear selection
        view.RemoveQuestTask();
        Assert.IsEmpty(quest1.Tasks);
        Assert.IsNull(view.SelectedQuestTask);

        // CanMoveQuestTaskDown / CanMoveQuestGoalDown must be false when selection is null
        quest1.Tasks.Add(new BioQuestTask(name: 201));
        quest1.Tasks.Add(new BioQuestTask(name: 202));
        view.SelectedQuestTask = null;
        Assert.IsFalse(view.CanMoveQuestTaskDown());

        view.SelectedQuestGoal = null;
        Assert.IsFalse(view.CanMoveQuestGoalDown());

        // Replacing Quests with a new object sharing the same key must update SelectedQuest to the new instance
        var newQuest1 = new BioQuest { IsMission = true };
        view.Quests = new ObservableCollection<KeyValuePair<int, BioQuest>> { new(1, newQuest1) };
        Assert.AreSame(newQuest1, view.SelectedQuest.Value);
    }

    [STATestMethod]
    public void StateEventMapViewDoesNotKeepStaleSelectionOnReloadAndHandlesNullPropertyName()
    {
        InitializeApplicationResources();
        var view = new StateEventMapView();

        var oldEvent = new BioStateEvent(new ObservableCollection<BioStateEventElement>
        {
            new BioStateEventElementBool(globalBool: 10)
        });
        view.AddStateEvent(5, oldEvent);
        Assert.AreSame(oldEvent, view.SelectedStateEvent.Value);

        // Replacing StateEvents with a new instance with the SAME ID must not retain oldEvent
        var newEvent = new BioStateEvent(new ObservableCollection<BioStateEventElement>
        {
            new BioStateEventElementBool(globalBool: 20)
        });
        view.StateEvents = new ObservableCollection<KeyValuePair<int, BioStateEvent>> { new(5, newEvent) };
        Assert.AreSame(newEvent, view.SelectedStateEvent.Value);

        // Wildcard PropertyChanged (null args, null PropertyName, empty PropertyName) must not throw
        var boolEl = (BioStateEventElementBool)newEvent.Elements[0];
        view.SelectedStateEventElement = boolEl;
        MethodInfo onPropertyChanged = typeof(BioStateEventElementBool).GetMethod(
            "OnPropertyChanged",
            BindingFlags.Instance | BindingFlags.NonPublic,
            null,
            [typeof(System.ComponentModel.PropertyChangedEventArgs)],
            null)!;
        onPropertyChanged.Invoke(boolEl, [null]);
        onPropertyChanged.Invoke(boolEl, [new System.ComponentModel.PropertyChangedEventArgs(null)]);
        onPropertyChanged.Invoke(boolEl, [new System.ComponentModel.PropertyChangedEventArgs(string.Empty)]);

        // SelectStateEvent must clear an active search filter so the target event becomes visible
        view.AddStateEvent(99, new BioStateEvent());
        view.StateEventSearchText = "5";
        Assert.HasCount(1, view.VisibleStateEvents);
        KeyValuePair<int, BioStateEvent> event99 = view.StateEvents.Single(p => p.Key == 99);
        view.SelectStateEvent(event99);
        Assert.AreEqual(99, view.SelectedStateEvent.Key);
        Assert.AreEqual(string.Empty, view.StateEventSearchText);
    }

    [STATestMethod]
    public void CodexMapViewPreventsDuplicatePageIdsAndClearsSearchOnGoTo()
    {
        InitializeApplicationResources();
        var view = new CodexMapView();

        view.AddCodexPage(10, new BioCodexPage(title: 111));
        view.AddCodexPage(10, new BioCodexPage(title: 222));

        Assert.HasCount(1, view.CodexPages);
        BioCodexMap map = view.ToCodexMap();
        Assert.AreEqual(111, map.Pages[10].Title);

        view.AddCodexPage(20, new BioCodexPage(title: 333));
        view.SearchText = "111";
        KeyValuePair<int, BioCodexPage> page20 = view.CodexPages.Single(p => p.Key == 20);
        view.GoToCodexPage(page20);
        Assert.AreEqual(20, view.SelectedCodexPage.Key);
        Assert.AreEqual(string.Empty, view.SearchText);
    }

    [STATestMethod]
    public void FindObjectUsagesFindsPlotItemsSubstateSiblingsConsequencesAndAllTaskEvals()
    {
        InitializeApplicationResources();
        var window = new PlotEditorWindow
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            Left = -10000,
            Top = -10000
        };
        try
        {
            // Populate two quests so TaskEvals filtering to quest 1 hides quest 2 from StateTaskLists
            var quest1 = new BioQuest();
            quest1.PlotItems.Add(new BioQuestPlotItem(name: 1, conditional: 777, state: 888));
            var quest2 = new BioQuest();

            window.QuestMapControl.AddQuest(1, quest1);
            window.QuestMapControl.AddQuest(2, quest2);
            window.QuestMapControl.BoolStateTaskListsControl.AddStateTaskList(50, new BioStateTaskList([new BioTaskEval(quest: 2, conditional: 777, state: 888)]));
            window.QuestMapControl.SelectedQuest = window.QuestMapControl.Quests.Single(q => q.Key == 1);

            // Populate consequence map with a substate sibling bool 888
            var substate = new BioStateEventElementSubstate(globalBool: 1, parentIndex: 2, siblingIndices: [888]);
            window.ConsequenceMapControl.AddStateEvent(300, new BioStateEvent([substate]));

            var findView = window.FindObjectUsagesControl;

            // 1. Plot Bool -> Plot Items (previously broken by "Plot Item" typo)
            findView.TypeToFind = "Plot Bool";
            findView.ObjectSectionCombo.SelectedItem = "Plot Items";
            findView.SearchTermText = "888";
            var plotItemResults = findView.SearchResults.ItemsSource.Cast<KeyValuePair<int, BioQuest>>().ToList();
            Assert.HasCount(1, plotItemResults);
            Assert.AreEqual(1, plotItemResults[0].Key);

            // 2. Plot Bool -> State Events (finds ConsequenceMap + Substate SiblingIndices)
            findView.ObjectSectionCombo.SelectedItem = "State Events";
            var stateEventResults = findView.SearchResults.ItemsSource.Cast<KeyValuePair<int, BioStateEvent>>().ToList();
            Assert.HasCount(1, stateEventResults);
            Assert.AreEqual(300, stateEventResults[0].Key);

            // 3. Plot Bool -> Task Evals (finds Quest 2's eval even while Quest 1 is selected!)
            findView.ObjectSectionCombo.SelectedItem = "Task Evals";
            var taskEvalResults = findView.SearchResults.ItemsSource.Cast<KeyValuePair<int, BioStateTaskList>>().ToList();
            Assert.HasCount(1, taskEvalResults);
            Assert.AreEqual(50, taskEvalResults[0].Key);

            // 4. Conditional -> Plot Items (previously broken by "Plot Item" typo)
            findView.TypeToFind = "Conditional";
            findView.ObjectSectionCombo.SelectedItem = "Plot Items";
            findView.SearchTermText = "777";
            var condPlotItems = findView.SearchResults.ItemsSource.Cast<KeyValuePair<int, BioQuest>>().ToList();
            Assert.HasCount(1, condPlotItems);
            Assert.AreEqual(1, condPlotItems[0].Key);

            // 5. Clearing SearchTermText clears results
            findView.SearchTermText = string.Empty;
            Assert.IsNull(findView.SearchResults.ItemsSource);

            // 6. GoToStateEvent with non-existent ID must not clear existing selection
            window.StateEventMapControl.AddStateEvent(42, new BioStateEvent());
            window.GoToStateEvent(999999);
            Assert.AreEqual(42, window.StateEventMapControl.SelectedStateEvent.Key);
        }
        finally
        {
            window.Close();
        }
    }

    [STATestMethod]
    public void SaveStagingLeavesEarlierExportsUnmodifiedOnLaterSerializationFailureAndSupportsRollback()
    {
        InitializeApplicationResources();
        LegendaryExplorerCore.LegendaryExplorerCoreLib.InitLib(System.Threading.Tasks.TaskScheduler.Default);

        using IMEPackage pkg = MEPackageHandler.CreateMemoryEmptyPackage("TestPlotSave.pcc", MEGame.LE3);
        var codexClass = new ImportEntry(pkg, 0, "BioCodexMap") { ClassName = "Class", PackageFile = "Core" };
        pkg.AddImport(codexClass);
        var codexExport = new ExportEntry(pkg, 0, "DataCodexMap", binary: LegendaryExplorerCore.Unreal.BinaryConverters.BioCodexMap.Create())
        {
            Class = codexClass
        };
        pkg.AddExport(codexExport);
        codexExport.DataChanged = false;

        var stateEventClass = new ImportEntry(pkg, 0, "BioStateEventMap") { ClassName = "Class", PackageFile = "Core" };
        pkg.AddImport(stateEventClass);
        var stateEventExport = new ExportEntry(pkg, 0, "StateTransitionMap", binary: LegendaryExplorerCore.Unreal.BinaryConverters.BioStateEventMap.Create())
        {
            Class = stateEventClass
        };
        pkg.AddExport(stateEventExport);
        stateEventExport.DataChanged = false;

        // Clear initial creation dirty flags so we can verify rollback does not leave the package or exports dirty
        using (var savedStream = pkg.SaveToStream(compress: false))
        {
            Assert.IsGreaterThan(0, savedStream.Length);
        }
        codexExport.DataChanged = false;
        codexExport.EntryHasPendingChanges = false;
        stateEventExport.DataChanged = false;
        stateEventExport.EntryHasPendingChanges = false;
        typeof(UnrealPackageFile).GetProperty(nameof(UnrealPackageFile.IsModified))!
            .SetValue(pkg, false);

        Assert.IsFalse(pkg.IsModified);
        Assert.IsFalse(codexExport.DataChanged);
        Assert.IsFalse(codexExport.EntryHasPendingChanges);
        Assert.IsFalse(stateEventExport.DataChanged);
        Assert.IsFalse(stateEventExport.EntryHasPendingChanges);

        byte[] originalCodexBytes = codexExport.Data;
        byte[] originalStateEventBytes = stateEventExport.Data;

        var window = new PlotEditorWindow
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            Left = -10000,
            Top = -10000
        };
        try
        {
            window.CodexMapControl.AddCodexPage(10, new BioCodexPage(title: 123));

            // Inject a duplicate key into StateEvents so the later StateTransitionMap serialization throws
            window.StateEventMapControl.StateEvents = new ObservableCollection<KeyValuePair<int, BioStateEvent>>
            {
                new(1, new BioStateEvent()),
                new(1, new BioStateEvent())
            };

            Assert.ThrowsExactly<ArgumentException>(() => window.PrepareSerializedPlotExports(pkg));

            // Earlier BioCodexMap export and package must remain completely untouched in memory
            CollectionAssert.AreEqual(originalCodexBytes, codexExport.Data);
            Assert.IsFalse(codexExport.DataChanged);
            Assert.IsFalse(codexExport.EntryHasPendingChanges);
            CollectionAssert.AreEqual(originalStateEventBytes, stateEventExport.Data);
            Assert.IsFalse(stateEventExport.DataChanged);
            Assert.IsFalse(stateEventExport.EntryHasPendingChanges);
            Assert.IsFalse(pkg.IsModified);

            // Now make StateTransitionMap valid, apply staged exports, and verify Rollback restores bytes & all dirty flags
            window.StateEventMapControl.StateEvents = new ObservableCollection<KeyValuePair<int, BioStateEvent>>
            {
                new(1, new BioStateEvent([new BioStateEventElementBool(globalBool: 42, newState: true)]))
            };

            var staged = window.PrepareSerializedPlotExports(pkg);
            Assert.HasCount(2, staged);

            ExportBinaryRollback rollback = PlotEditorWindow.ApplyStagedExports(pkg, staged);
            Assert.IsTrue(pkg.IsModified);
            Assert.IsTrue(codexExport.DataChanged);
            Assert.IsTrue(codexExport.EntryHasPendingChanges);
            Assert.IsTrue(stateEventExport.DataChanged);
            Assert.IsTrue(stateEventExport.EntryHasPendingChanges);
            CollectionAssert.AreNotEqual(originalCodexBytes, codexExport.Data);
            CollectionAssert.AreNotEqual(originalStateEventBytes, stateEventExport.Data);

            rollback.Rollback();
            CollectionAssert.AreEqual(originalCodexBytes, codexExport.Data);
            Assert.IsFalse(codexExport.DataChanged);
            Assert.IsFalse(codexExport.EntryHasPendingChanges);
            CollectionAssert.AreEqual(originalStateEventBytes, stateEventExport.Data);
            Assert.IsFalse(stateEventExport.DataChanged);
            Assert.IsFalse(stateEventExport.EntryHasPendingChanges);
            Assert.IsFalse(pkg.IsModified);

            // Verify rollback also preserves pre-existing dirty state on the package and previously modified exports
            codexExport.DataChanged = true;
            codexExport.EntryHasPendingChanges = true;
            Assert.IsTrue(pkg.IsModified);
            Assert.IsFalse(stateEventExport.DataChanged);
            Assert.IsFalse(stateEventExport.EntryHasPendingChanges);

            ExportBinaryRollback rollbackWithPriorDirty = PlotEditorWindow.ApplyStagedExports(pkg, staged);
            rollbackWithPriorDirty.Rollback();
            Assert.IsTrue(pkg.IsModified);
            Assert.IsTrue(codexExport.DataChanged);
            Assert.IsTrue(codexExport.EntryHasPendingChanges);
            Assert.IsFalse(stateEventExport.DataChanged);
            Assert.IsFalse(stateEventExport.EntryHasPendingChanges);
        }
        finally
        {
            window.Close();
        }
    }
}
