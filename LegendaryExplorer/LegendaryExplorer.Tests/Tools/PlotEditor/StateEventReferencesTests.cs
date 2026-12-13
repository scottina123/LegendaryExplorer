using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Gammtek.Conduit.MassEffect3.SFXGame.StateEventMap;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.SharedUI.Controls;
using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorer.Tools.PlotEditor;
using LegendaryExplorerCore.Packages;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.Tools.PlotEditor;

[TestClass]
public class StateEventReferencesTests
{
    [TestCleanup]
    public void Cleanup()
    {
        PlotReferencesStore.ClearCache();
    }

    [TestMethod]
    public void TryGetElementPlotTarget_MapsAllSupportedStateEventElementTypes()
    {
        Assert.IsTrue(StateEventMapView.TryGetElementPlotTarget(new BioStateEventElementBool(globalBool: 17679), out PlotRecordType boolType, out int boolId, out string boolLabel));
        Assert.AreEqual(PlotRecordType.Bool, boolType);
        Assert.AreEqual(17679, boolId);
        Assert.AreEqual("Bool #17679", boolLabel);

        Assert.IsTrue(StateEventMapView.TryGetElementPlotTarget(new BioStateEventElementSubstate(globalBool: 512), out PlotRecordType subType, out int subId, out string subLabel));
        Assert.AreEqual(PlotRecordType.Bool, subType);
        Assert.AreEqual(512, subId);
        Assert.AreEqual("Substate #512", subLabel);

        Assert.IsTrue(StateEventMapView.TryGetElementPlotTarget(new BioStateEventElementInt(globalInt: 42), out PlotRecordType intType, out int intId, out string intLabel));
        Assert.AreEqual(PlotRecordType.Int, intType);
        Assert.AreEqual(42, intId);
        Assert.AreEqual("Int #42", intLabel);

        Assert.IsTrue(StateEventMapView.TryGetElementPlotTarget(new BioStateEventElementFloat(globalFloat: 7), out PlotRecordType floatType, out int floatId, out string floatLabel));
        Assert.AreEqual(PlotRecordType.Float, floatType);
        Assert.AreEqual(7, floatId);
        Assert.AreEqual("Float #7", floatLabel);

        Assert.IsTrue(StateEventMapView.TryGetElementPlotTarget(new BioStateEventElementConsequence(consequence: 99), out PlotRecordType consType, out int consId, out string consLabel));
        Assert.AreEqual(PlotRecordType.Transition, consType);
        Assert.AreEqual(99, consId);
        Assert.AreEqual("Consequence #99", consLabel);

        Assert.IsFalse(StateEventMapView.TryGetElementPlotTarget(new BioStateEventElementFunction(), out _, out _, out _));
        Assert.IsFalse(StateEventMapView.TryGetElementPlotTarget(new BioStateEventElementLocalBool(), out _, out _, out _));
        Assert.IsFalse(StateEventMapView.TryGetElementPlotTarget(new BioStateEventElementLocalInt(), out _, out _, out _));
        Assert.IsFalse(StateEventMapView.TryGetElementPlotTarget(new BioStateEventElementLocalFloat(), out _, out _, out _));
        Assert.IsFalse(StateEventMapView.TryGetElementPlotTarget(null, out _, out _, out _));
    }

    [STATestMethod]
    public void StateEventMapView_ReferencesPaneSupportsStateEventsAndIndividualElementsAndRemembersState()
    {
        typeof(Application).GetField("_resourceAssembly", BindingFlags.Static | BindingFlags.NonPublic)!
            .SetValue(null, typeof(PlotEditorWindow).Assembly);
        if (Application.Current == null)
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources = (ResourceDictionary)Application.LoadComponent(
                new Uri("/LegendaryExplorer;component/AppResources.xaml", UriKind.Relative));
        }

        bool originalSetting = Settings.PlotEditor_ShowReferencesPane;
        Settings.PlotEditor_ShowReferencesPane = false;
        try
        {
            var view = new StateEventMapView();
            var pane = view.FindName("ReferencesPane") as Border;
            var splitter = view.FindName("ReferencesPaneSplitter") as GridSplitter;
            var listBox = view.FindName("ReferencesListBox") as ListBoxScroll;
            var filterBox = view.FindName("ReferencesFilterTextBox") as WatermarkTextBox;
            var toggleButton = view.FindName("ReferencesPaneToggleButton") as ToggleButton;
            var stateEventRadio = view.FindName("StateEventScopeRadio") as RadioButton;
            var elementRadio = view.FindName("ElementScopeRadio") as RadioButton;

            Assert.IsNotNull(pane);
            Assert.IsNotNull(splitter);
            Assert.IsNotNull(listBox);
            Assert.IsNotNull(filterBox);
            Assert.IsNotNull(toggleButton);
            Assert.IsNotNull(stateEventRadio);
            Assert.IsNotNull(elementRadio);

            // Collapsed by default until the user expands it
            Assert.IsFalse(view.ShowReferencesPane);
            Assert.AreEqual(Visibility.Collapsed, pane.Visibility);
            Assert.AreEqual(Visibility.Collapsed, splitter.Visibility);

            // Populate a state event with multiple individual elements
            var boolEl1 = new BioStateEventElementBool(globalBool: 17679, newState: true);
            var boolEl2 = new BioStateEventElementBool(globalBool: 17664, newState: true);
            var funcEl = new BioStateEventElementFunction(parameter: 5);
            var stateEvent = new BioStateEvent(new ObservableCollection<BioStateEventElement> { boolEl1, boolEl2, funcEl });
            var pair = new KeyValuePair<int, BioStateEvent>(8, stateEvent);
            view.StateEvents = new ObservableCollection<KeyValuePair<int, BioStateEvent>> { pair };
            view.SelectedStateEvent = pair;
            view.SelectedStateEventElement = boolEl1;

            // Still collapsed until user chooses to expand
            Assert.AreEqual(Visibility.Collapsed, pane.Visibility);

            // Expand pane and supply snapshot with both transition and bool references
            view.ShowReferencesPane = true;
            Assert.AreEqual(Visibility.Visible, pane.Visibility);
            Assert.AreEqual(Visibility.Visible, splitter.Visibility);

            var db = new AssetDB
            {
                Game = MEGame.LE3,
                ContentDir = ["BIOGame", "DLC_MOD_Henchmen"],
                FileList =
                [
                    new FileNameDirKeyPair("BioD_Nor_100Cabin.pcc", 0),
                    new FileNameDirKeyPair("Conditionals.cnd", 0),
                    new FileNameDirKeyPair("BioD_Mod_Squad.pcc", 1)
                ]
            };
            db.PlotUsages.Transitions.Add(new PlotRecord(PlotRecordType.Transition, 8)
            {
                Usages =
                [
                    new PlotUsage(0, 410, false, PlotUsageContext.Sequence),
                    new PlotUsage(2, 55, true, PlotUsageContext.Dialogue, 600001)
                ]
            });
            db.PlotUsages.Bools.Add(new PlotRecord(PlotRecordType.Bool, 17679)
            {
                Usages =
                [
                    new PlotUsage(1, 2592, false, PlotUsageContext.CndFile, 2592),
                    new PlotUsage(0, 411, false, PlotUsageContext.Sequence),
                    new PlotUsage(2, 99, true, PlotUsageContext.Dialogue, 600002)
                ]
            });
            db.PlotUsages.Bools.Add(new PlotRecord(PlotRecordType.Bool, 17664)
            {
                Usages =
                [
                    new PlotUsage(1, 3001, false, PlotUsageContext.CndFile, 3001)
                ]
            });

            PlotReferencesSnapshot snapshot = PlotReferencesSnapshot.BuildFromAssetDB(db, MEGame.LE3, DateTime.UtcNow);
            view.ApplyReferencesLoadResult(new PlotReferencesLoadResult(MEGame.LE3, snapshot, null, false));

            // Default active scope is State Event
            Assert.IsTrue(view.IsStateEventScopeSelected);
            Assert.AreEqual("Event #8 (2)", view.StateEventScopeLabel);
            Assert.AreEqual("Bool #17679 (3)", view.ElementScopeLabel);
            Assert.HasCount(2, view.FilteredPlotReferences);
            Assert.AreEqual("References (2)", view.ReferencesHeaderText);
            Assert.IsFalse(view.HasReferencesStatusMessage);

            // Switch to Element scope to inspect Bool 17679 references
            view.IsElementScopeSelected = true;
            Assert.IsTrue(view.IsElementScopeSelected);
            Assert.HasCount(3, view.FilteredPlotReferences);
            Assert.AreEqual("References (3)", view.ReferencesHeaderText);
            Assert.AreEqual("CndEd", view.FilteredPlotReferences[0].Tool);

            // Filter narrows visible references
            view.ReferencesFilterText = "Conditionals";
            Assert.HasCount(1, view.FilteredPlotReferences);
            Assert.AreEqual("References (1 / 3)", view.ReferencesHeaderText);

            // Clear filter and switch to the second element (Bool 17664)
            view.ReferencesFilterText = string.Empty;
            view.SelectedStateEventElement = boolEl2;
            Assert.AreEqual("Bool #17664 (1)", view.ElementScopeLabel);
            Assert.HasCount(1, view.FilteredPlotReferences);

            // Editing GlobalBool live updates element references
            boolEl2.GlobalBool = 17679;
            Assert.AreEqual("Bool #17679 (3)", view.ElementScopeLabel);
            Assert.HasCount(3, view.FilteredPlotReferences);

            // Selecting a Function element shows a clear non-global status message
            view.SelectedStateEventElement = funcEl;
            Assert.IsEmpty(view.FilteredPlotReferences);
            Assert.IsTrue(view.HasReferencesStatusMessage);
            Assert.IsFalse(view.ShowOpenAssetDatabaseAction);

            // Verify PlotEditorWindow remembers expanded state and gives sibling views distinct scope groups
            Settings.PlotEditor_ShowReferencesPane = true;
            var plotWindow = new PlotEditorWindow
            {
                ShowActivated = false,
                ShowInTaskbar = false,
                Left = -10000,
                Top = -10000
            };
            try
            {
                Assert.IsTrue(plotWindow.StateEventMapControl.ShowReferencesPane);
                Assert.IsTrue(plotWindow.ConsequenceMapControl.ShowReferencesPane);
                Assert.AreNotEqual(
                    plotWindow.StateEventMapControl.ReferenceScopeGroupName,
                    plotWindow.ConsequenceMapControl.ReferenceScopeGroupName);
            }
            finally
            {
                plotWindow.Close();
            }
        }
        finally
        {
            Settings.PlotEditor_ShowReferencesPane = originalSetting;
        }
    }
}
