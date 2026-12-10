using System;
using System.IO;
using System.Reflection;
using System.Windows;
using LegendaryExplorer.SharedUI.Controls;
using LegendaryExplorer.Tools.ConditionalsEditor;
using LegendaryExplorer.Tools.PlotEditor;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.PlotDatabase;
using LegendaryExplorerCore.PlotDatabase.PlotElements;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.Tools.ConditionalsEditor;

[TestClass]
public class ConditionalLabelStoreTests
{
    [TestCleanup]
    public void Cleanup()
    {
        PlotDatabases.ResetUserConditionalLabels();
    }

    [TestMethod]
    public void UserSemanticNameTakesPrecedenceOverBiowareAndPlotDatabaseWithFallback()
    {
        string tempAppData = Path.Combine(Path.GetTempPath(), $"lex_cnd_labels_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempAppData);
        try
        {
            PlotDatabases.LoadUserConditionalLabels(tempAppData);

            // Conditional 2592 has a BioWare basegame Plot Database path
            string biowareFallback = PlotDatabases.FindPlotConditionalByID(2592, MEGame.LE3)?.Path;
            Assert.IsFalse(string.IsNullOrEmpty(biowareFallback));

            // Without a user semantic name, FindPlotConditionalPathByID falls back to BioWare / Plot Database
            Assert.AreEqual(biowareFallback, PlotDatabases.FindPlotConditionalPathByID(2592, MEGame.LE3));
            Assert.AreEqual(biowareFallback, PlotDatabases.FindPlotPathFromID(2592, PlotElementType.Conditional, MEGame.LE3));

            // Setting a user semantic name overrides BioWare / Plot Database for both LE3 and ME3
            var saved = ConditionalLabelStore.SetUserLabel(2592, "Chakwas in Medbay", MEGame.LE3, tempAppData);
            Assert.IsTrue(saved.HasUserLabel);
            Assert.AreEqual("Chakwas in Medbay", saved.UserLabel);
            Assert.AreEqual(biowareFallback, saved.FallbackPath);
            Assert.AreEqual("Chakwas in Medbay", saved.DisplayPath);

            Assert.AreEqual("Chakwas in Medbay", PlotDatabases.FindPlotConditionalPathByID(2592, MEGame.LE3));
            Assert.AreEqual("Chakwas in Medbay", PlotDatabases.FindPlotConditionalPathByID(2592, MEGame.ME3));
            Assert.AreEqual("Chakwas in Medbay", PlotDatabases.FindPlotPathFromID(2592, PlotElementType.Conditional, MEGame.LE3));

            // PlotPathConverter used in Plot Editor returns user semantic name first
            var converter = new PlotPathConverter();
            Assert.AreEqual("Chakwas in Medbay", converter.Convert([MEGame.LE3, 2592], typeof(string), "conditional", null));

            // Reload from disk and verify persistence
            PlotDatabases.ResetUserConditionalLabels();
            PlotDatabases.LoadUserConditionalLabels(tempAppData);
            Assert.AreEqual("Chakwas in Medbay", PlotDatabases.FindPlotConditionalPathByID(2592, MEGame.LE3));

            // Clearing user label restores BioWare / Plot Database fallback
            var cleared = ConditionalLabelStore.SetUserLabel(2592, "   ", MEGame.LE3, tempAppData);
            Assert.IsFalse(cleared.HasUserLabel);
            Assert.AreEqual(biowareFallback, cleared.DisplayPath);
            Assert.AreEqual(biowareFallback, PlotDatabases.FindPlotConditionalPathByID(2592, MEGame.LE3));
        }
        finally
        {
            PlotDatabases.ResetUserConditionalLabels();
            if (Directory.Exists(tempAppData))
            {
                Directory.Delete(tempAppData, recursive: true);
            }
        }
    }

    [TestMethod]
    public void CustomConditionalIdWithoutPlotDatabaseEntryPersistsUserLabel()
    {
        string tempAppData = Path.Combine(Path.GetTempPath(), $"lex_cnd_labels_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempAppData);
        try
        {
            PlotDatabases.LoadUserConditionalLabels(tempAppData);
            const int customId = 987654;

            Assert.IsNull(PlotDatabases.FindPlotConditionalPathByID(customId, MEGame.LE3));

            var saved = ConditionalLabelStore.SetUserLabel(customId, "My Mod Quest Ready", MEGame.LE3, tempAppData);
            Assert.AreEqual("My Mod Quest Ready", saved.DisplayPath);
            Assert.IsNull(saved.FallbackPath);

            PlotDatabases.ResetUserConditionalLabels();
            PlotDatabases.LoadUserConditionalLabels(tempAppData);
            Assert.AreEqual("My Mod Quest Ready", PlotDatabases.FindPlotConditionalPathByID(customId, MEGame.LE3));
        }
        finally
        {
            PlotDatabases.ResetUserConditionalLabels();
            if (Directory.Exists(tempAppData))
            {
                Directory.Delete(tempAppData, recursive: true);
            }
        }
    }

    [STATestMethod]
    public void ConditionalsEditorAndPlotEditorViewsLoadCleanlyWithConditionalLabels()
    {
        typeof(Application).GetField("_resourceAssembly", BindingFlags.Static | BindingFlags.NonPublic)!
            .SetValue(null, typeof(ConditionalsEditorWindow).Assembly);
        if (Application.Current == null)
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources = (ResourceDictionary)Application.LoadComponent(
                new Uri("/LegendaryExplorer;component/AppResources.xaml", UriKind.Relative));
        }

        var cndWindow = new ConditionalsEditorWindow
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            Left = -10000,
            Top = -10000
        };
        try
        {
            var labelBox = cndWindow.FindName("ConditionalLabelTextBox") as WatermarkTextBox;
            Assert.IsNotNull(labelBox, "ConditionalLabelTextBox should exist and resolve via x:Name.");
            Assert.IsFalse(labelBox.IsReadOnly, "Label box should allow overriding any conditional, including basegame ones.");
            Assert.IsNotNull(cndWindow.SetLabelCommand);
            Assert.IsNotNull(cndWindow.ClearLabelCommand);
        }
        finally
        {
            cndWindow.Close();
        }

        // Also verify modified Plot Editor views instantiate cleanly without XamlParseException
        var questView = new QuestMapView();
        var taskListView = new StateTaskListsView();
        Assert.IsNotNull(questView);
        Assert.IsNotNull(taskListView);
    }
}
