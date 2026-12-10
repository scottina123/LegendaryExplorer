using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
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

    [STATestMethod]
    public void StateEventMapViewAndPlotDatabaseWindowLoadWithSemanticLabelControls()
    {
        typeof(Application).GetField("_resourceAssembly", BindingFlags.Static | BindingFlags.NonPublic)!
            .SetValue(null, typeof(PlotManagerWindow).Assembly);
        if (Application.Current == null)
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources = (ResourceDictionary)Application.LoadComponent(
                new Uri("/LegendaryExplorer;component/AppResources.xaml", UriKind.Relative));
        }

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

        var plotPicker = new PlotPickerDialog(MEGame.LE3, PlotRecordType.Conditional)
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            Left = -10000,
            Top = -10000
        };
        try
        {
            Assert.AreEqual(4, plotPicker.SelectedTabIndex);
            Assert.AreEqual(4, plotPicker.SelectedFavoritesSubTabIndex);
            Assert.IsFalse(plotPicker.IsFavoritesTabSelected);
            Assert.IsNotNull(plotPicker.FindName("SearchTextBox") as WatermarkTextBox);
            var typeTabs = plotPicker.FindName("PlotTypeTabControl") as System.Windows.Controls.TabControl;
            Assert.IsNotNull(typeTabs);
            Assert.HasCount(6, typeTabs.Items);
            var favSubTabs = plotPicker.FindName("FavoritesSubTabControl") as System.Windows.Controls.TabControl;
            Assert.IsNotNull(favSubTabs, "FavoritesSubTabControl should exist and resolve via x:Name.");
            Assert.HasCount(5, favSubTabs.Items);
            Assert.IsNotNull(plotPicker.FindName("SelectButton") as System.Windows.Controls.Button);
            var plotsGrid = plotPicker.FindName("PlotsGrid") as System.Windows.Controls.DataGrid;
            Assert.IsNotNull(plotsGrid, "PlotsGrid DataGrid should exist and resolve via x:Name.");
            Assert.HasCount(5, plotsGrid.Columns);

            plotPicker.SelectedTabIndex = 5;
            Assert.IsTrue(plotPicker.IsFavoritesTabSelected);
        }
        finally
        {
            plotPicker.Close();
        }
    }
}
