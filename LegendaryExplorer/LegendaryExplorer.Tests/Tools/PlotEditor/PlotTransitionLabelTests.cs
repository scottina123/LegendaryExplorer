using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using Gammtek.Conduit.MassEffect3.SFXGame.StateEventMap;
using LegendaryExplorer.Dialogs;
using LegendaryExplorer.SharedUI.Controls;
using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorer.Tools.ConditionalsEditor;
using LegendaryExplorer.Tools.PlotDatabase;
using LegendaryExplorer.Tools.PlotEditor;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.PlotDatabase;
using LegendaryExplorerCore.PlotDatabase.PlotElements;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.Tools.PlotEditor;

[TestClass]
public class PlotTransitionLabelTests
{
    [TestCleanup]
    public void Cleanup()
    {
        PlotDatabases.ResetUserTransitionLabels();
        PlotDatabases.ResetUserConditionalLabels();
    }

    [TestMethod]
    public void UserTransitionSemanticNameTakesPrecedenceOverBiowareAndPlotDatabaseWithFallback()
    {
        string tempAppData = Path.Combine(Path.GetTempPath(), $"lex_trans_labels_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempAppData);
        try
        {
            PlotDatabases.LoadUserTransitionLabels(tempAppData);

            // Pick a real BioWare LE3 transition ID from the basegame plot database
            var baseTransition = PlotDatabases.Le3PlotDatabase.Transitions.Values.First();
            int transitionId = baseTransition.PlotId;
            string biowareFallback = baseTransition.Path;
            Assert.IsFalse(string.IsNullOrEmpty(biowareFallback));

            // Without a user semantic name, falls back to BioWare / Plot Database
            Assert.AreEqual(biowareFallback, PlotDatabases.FindPlotTransitionPathByID(transitionId, MEGame.LE3));
            Assert.AreEqual(biowareFallback, PlotDatabases.FindPlotPathFromID(transitionId, PlotElementType.Transition, MEGame.LE3));
            Assert.AreEqual(biowareFallback, PlotDatabases.FindPlotPathFromID(transitionId, PlotElementType.Consequence, MEGame.LE3));

            // Setting a user semantic name takes priority for both LE3 and ME3
            PlotDatabases.SetUserTransitionLabel(transitionId, MEGame.LE3, "Unlock Cabin Romance Scene", tempAppData);
            Assert.AreEqual("Unlock Cabin Romance Scene", PlotDatabases.FindPlotTransitionPathByID(transitionId, MEGame.LE3));
            Assert.AreEqual("Unlock Cabin Romance Scene", PlotDatabases.FindPlotTransitionPathByID(transitionId, MEGame.ME3));
            Assert.AreEqual("Unlock Cabin Romance Scene", PlotDatabases.FindPlotPathFromID(transitionId, PlotElementType.Transition, MEGame.LE3));
            Assert.AreEqual("Unlock Cabin Romance Scene", PlotDatabases.FindPlotPathFromID(transitionId, PlotElementType.Consequence, MEGame.LE3));

            // PlotPathConverter used in Plot Editor returns user semantic name first
            var converter = new PlotPathConverter();
            Assert.AreEqual("Unlock Cabin Romance Scene", converter.Convert([MEGame.LE3, transitionId], typeof(string), "transition", null));

            // Reload from disk and verify persistence
            PlotDatabases.ResetUserTransitionLabels();
            PlotDatabases.LoadUserTransitionLabels(tempAppData);
            Assert.AreEqual("Unlock Cabin Romance Scene", PlotDatabases.FindPlotTransitionPathByID(transitionId, MEGame.LE3));

            // Clearing user label restores BioWare / Plot Database fallback
            PlotDatabases.SetUserTransitionLabel(transitionId, MEGame.LE3, "   ", tempAppData);
            Assert.AreEqual(biowareFallback, PlotDatabases.FindPlotTransitionPathByID(transitionId, MEGame.LE3));
        }
        finally
        {
            PlotDatabases.ResetUserTransitionLabels();
            if (Directory.Exists(tempAppData))
            {
                Directory.Delete(tempAppData, recursive: true);
            }
        }
    }

    [TestMethod]
    public void CustomTransitionIdWithoutPlotDatabaseEntryPersistsUserLabelAcrossGamesSeparately()
    {
        string tempAppData = Path.Combine(Path.GetTempPath(), $"lex_trans_labels_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempAppData);
        try
        {
            PlotDatabases.LoadUserTransitionLabels(tempAppData);
            const int customId = 994321;

            Assert.IsNull(PlotDatabases.FindPlotTransitionPathByID(customId, MEGame.LE3));
            Assert.IsNull(PlotDatabases.FindPlotTransitionPathByID(customId, MEGame.LE2));

            PlotDatabases.SetUserTransitionLabel(customId, MEGame.LE3, "LE3 Custom Transition", tempAppData);
            PlotDatabases.SetUserTransitionLabel(customId, MEGame.LE2, "LE2 Custom Transition", tempAppData);

            PlotDatabases.ResetUserTransitionLabels();
            PlotDatabases.LoadUserTransitionLabels(tempAppData);

            Assert.AreEqual("LE3 Custom Transition", PlotDatabases.FindPlotTransitionPathByID(customId, MEGame.LE3));
            Assert.AreEqual("LE3 Custom Transition", PlotDatabases.FindPlotTransitionPathByID(customId, MEGame.ME3));
            Assert.AreEqual("LE2 Custom Transition", PlotDatabases.FindPlotTransitionPathByID(customId, MEGame.LE2));
            Assert.AreEqual("LE2 Custom Transition", PlotDatabases.FindPlotTransitionPathByID(customId, MEGame.ME2));
        }
        finally
        {
            PlotDatabases.ResetUserTransitionLabels();
            if (Directory.Exists(tempAppData))
            {
                Directory.Delete(tempAppData, recursive: true);
            }
        }
    }

    private static void InitializeApplicationResources()
    {
        typeof(Application).GetField("_resourceAssembly", BindingFlags.Static | BindingFlags.NonPublic)!
            .SetValue(null, typeof(PlotManagerWindow).Assembly);
        if (Application.Current == null)
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources = (ResourceDictionary)Application.LoadComponent(
                new Uri("/LegendaryExplorer;component/AppResources.xaml", UriKind.Relative));
        }
    }

    [STATestMethod]
    public void StateEventSearchKeepsOriginalPlotPathsAndSemanticNamesSearchable()
    {
        InitializeApplicationResources();
        var transition = PlotDatabases.Le3PlotDatabase.Transitions.Values.First(t => t.Path.Contains('.'));
        var plot = PlotDatabases.Le3PlotDatabase.Bools.Values.First(b => b.PlotId > 1000 && b.Path.Contains('.'));
        var flag = new BioStateEventElementBool(plot.PlotId, true);
        var number = new BioStateEventElementInt(newValue: 42);

        // Keep the test labels in memory, independent of any user label files.
        PlotDatabases.ResetUserTransitionLabels();
        PlotDatabases.ResetUserBoolLabels();
        try
        {
            PlotDatabases.SetUserTransitionLabel(transition.PlotId, MEGame.LE3, "Rescue outcome");
            PlotDatabases.SetUserBoolLabel(plot.PlotId, MEGame.LE3, "Crew rescued");
            var view = new StateEventMapView();
            view.AddStateEvent(transition.PlotId, new BioStateEvent([flag, number]) { PlotPath = "Rescue outcome" });

            foreach (string query in new[] { transition.PlotId.ToString(), plot.PlotId.ToString(),
                         transition.Path, plot.Path, "OUTCOME", "crew rescued" })
            {
                view.StateEventSearchText = query;
                Assert.AreEqual(transition.PlotId, view.VisibleStateEvents.Single().Key, query);
            }

            view.SearchPlotNames = false;
            Assert.AreEqual(0, view.VisibleStateEvents.Count);
            view.SearchPlotNames = true;
            view.Measure(new Size(1200, 600));
            view.Arrange(new Rect(0, 0, 1200, 600));
            foreach (string query in new[] { plot.PlotId.ToString(), plot.Path, "CREW RESCUED", "True" })
            {
                view.StateEventElementSearchBox.Text = query;
                Assert.AreSame(flag, view.StateEventElementsListBox.Items.Cast<object>().Single(), query);
            }

            view.StateEventElementSearchBox.Text = "42";
            Assert.AreSame(number, view.SelectedStateEventElement);
            CollectionAssert.AreEqual(new BioStateEventElement[] { flag, number },
                view.ToStateEventMap().StateEvents[transition.PlotId].Elements.ToArray());
        }
        finally
        {
            PlotDatabases.ResetUserBoolLabels();
        }
    }

    [STATestMethod]
    public void StateEventMapViewAndPlotDatabaseWindowLoadWithSemanticLabelControls()
    {
        InitializeApplicationResources();
        var stateEventView = new StateEventMapView();
        var stateEventLabelBox = stateEventView.FindName("StateEventLabelTextBox") as WatermarkTextBox;
        Assert.IsNotNull(stateEventLabelBox, "StateEventLabelTextBox should exist and resolve via x:Name.");

        var plotDbWindow = new PlotManagerWindow
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            Left = -10000,
            Top = -10000
        };
        try
        {
            var semanticBox = plotDbWindow.FindName("SemanticLabelTextBox") as WatermarkTextBox;
            Assert.IsNotNull(semanticBox, "SemanticLabelTextBox should exist and resolve via x:Name.");
            Assert.IsNotNull(plotDbWindow.SetSemanticLabelCommand);
            Assert.IsNotNull(plotDbWindow.ClearSemanticLabelCommand);

            var updateAssetDbButton = plotDbWindow.FindName("UpdateAssetDBButton") as System.Windows.Controls.Button;
            Assert.IsNotNull(updateAssetDbButton, "UpdateAssetDBButton should exist and resolve via x:Name.");
            Assert.AreEqual("Update Asset DB", updateAssetDbButton.Content);
            Assert.IsNotNull(plotDbWindow.UpdateAssetDBCommand);
        }
        finally
        {
            plotDbWindow.Close();
        }

        var conditionalsWindow = new ConditionalsEditorWindow
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            Left = -10000,
            Top = -10000
        };
        try
        {
            var condUpdateBtn = conditionalsWindow.FindName("UpdateAssetDBButton") as System.Windows.Controls.Button;
            Assert.IsNotNull(condUpdateBtn, "ConditionalsEditorWindow UpdateAssetDBButton should exist and resolve via x:Name.");
            Assert.AreEqual("Update Asset DB", condUpdateBtn.Content);
            Assert.IsNotNull(conditionalsWindow.UpdateAssetDBCommand);
        }
        finally
        {
            conditionalsWindow.Close();
        }

        var plotEditorWindow = new PlotEditorWindow
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            Left = -10000,
            Top = -10000
        };
        try
        {
            var plotEdUpdateBtn = plotEditorWindow.FindName("UpdateAssetDBButton") as System.Windows.Controls.Button;
            Assert.IsNotNull(plotEdUpdateBtn, "PlotEditorWindow UpdateAssetDBButton should exist and resolve via x:Name.");
            Assert.AreEqual("Update Asset DB", plotEdUpdateBtn.Content);
            Assert.IsNotNull(plotEditorWindow.UpdateAssetDBCommand);
        }
        finally
        {
            plotEditorWindow.Close();
        }

        var plotPicker = new PlotPickerDialog(MEGame.LE3, PlotRecordType.Bool)
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            Left = -10000,
            Top = -10000
        };
        try
        {
            Assert.HasCount(1, plotPicker.AllowedTypes);
            Assert.AreEqual(PlotRecordType.Bool, plotPicker.AllowedTypes[0]);
            Assert.AreEqual("Select Plot Bool (LE3)", plotPicker.Title);
            Assert.AreEqual(0, plotPicker.SelectedTabIndex);
            Assert.IsFalse(plotPicker.IsFavoritesTabSelected);
            Assert.IsFalse(plotPicker.ShowFavoritesSubTabs);
            Assert.IsNotNull(plotPicker.FindName("SearchTextBox") as WatermarkTextBox);
            var typeTabs = plotPicker.FindName("PlotTypeTabControl") as System.Windows.Controls.TabControl;
            Assert.IsNotNull(typeTabs);
            Assert.HasCount(2, typeTabs.Items);
            Assert.AreEqual("Bools", ((System.Windows.Controls.TabItem)typeTabs.Items[0]).Header);
            Assert.AreEqual("★ Favorites", ((System.Windows.Controls.TabItem)typeTabs.Items[1]).Header);
            var favSubTabs = plotPicker.FindName("FavoritesSubTabControl") as System.Windows.Controls.TabControl;
            Assert.IsNotNull(favSubTabs, "FavoritesSubTabControl should exist and resolve via x:Name.");
            Assert.HasCount(1, favSubTabs.Items);
            Assert.IsNotNull(plotPicker.FindName("SelectButton") as System.Windows.Controls.Button);
            var plotsGrid = plotPicker.FindName("PlotsGrid") as System.Windows.Controls.DataGrid;
            Assert.IsNotNull(plotsGrid, "PlotsGrid DataGrid should exist and resolve via x:Name.");
            Assert.HasCount(5, plotsGrid.Columns);

            plotPicker.SelectedTabIndex = 1;
            Assert.IsTrue(plotPicker.IsFavoritesTabSelected);
            Assert.IsFalse(plotPicker.ShowFavoritesSubTabs);
        }
        finally
        {
            plotPicker.Close();
        }

        var multiTypePicker = new PlotPickerDialog(
            MEGame.LE3,
            PlotRecordType.Conditional,
            allowedTypes: [PlotRecordType.Bool, PlotRecordType.Conditional])
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            Left = -10000,
            Top = -10000
        };
        try
        {
            Assert.HasCount(2, multiTypePicker.AllowedTypes);
            Assert.AreEqual(1, multiTypePicker.SelectedTabIndex);
            Assert.AreEqual(1, multiTypePicker.SelectedFavoritesSubTabIndex);
            var typeTabs = multiTypePicker.FindName("PlotTypeTabControl") as System.Windows.Controls.TabControl;
            Assert.IsNotNull(typeTabs);
            Assert.HasCount(3, typeTabs.Items);
            Assert.AreEqual("Bools", ((System.Windows.Controls.TabItem)typeTabs.Items[0]).Header);
            Assert.AreEqual("Conditionals", ((System.Windows.Controls.TabItem)typeTabs.Items[1]).Header);
            Assert.AreEqual("★ Favorites", ((System.Windows.Controls.TabItem)typeTabs.Items[2]).Header);

            multiTypePicker.SelectedTabIndex = 2;
            Assert.IsTrue(multiTypePicker.IsFavoritesTabSelected);
            Assert.IsTrue(multiTypePicker.ShowFavoritesSubTabs);
        }
        finally
        {
            multiTypePicker.Close();
        }
    }
}
