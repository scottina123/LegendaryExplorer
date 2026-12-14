using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LegendaryExplorer.Misc;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorer.Tools.LevelEditor.Scene3D;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.PlotDatabase;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.Tools.AssetDatabase;

[TestClass]
[DoNotParallelize]
public class AssetDBStartupPerformanceTests
{
    private string _tempDir;

    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [TestInitialize]
    public void Setup()
    {
        AssetDBCache.Clear();
        _tempDir = Path.Combine(Path.GetTempPath(), $"LEX_AssetDBCacheTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        AssetDBCache.Clear();
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Ignore transient file cleanup locks in temp folder.
        }
    }

    [TestMethod]
    public async Task AssetDBCache_PopulatesSynchronouslyOnHit_AndIsolatesPerWindowMutations()
    {
        string dbPath = Path.Combine(_tempDir, "AssetDBLE3.zip");
        AssetDB original = CreateSampleDatabase(MEGame.LE3, "BioD_CitHub.pcc", 1001, 2001);
        AssetDBPlotUpdater.SaveDatabaseArchive(MEGame.LE3, dbPath, original);
        AssetDBCache.Clear();

        var firstLoad = new AssetDB();
        Assert.IsFalse(AssetDBCache.TryPopulateFromCache(dbPath, MEGame.LE3, firstLoad));

        await AssetDatabaseWindow.LoadDatabase(dbPath, MEGame.LE3, firstLoad, CancellationToken.None);
        Assert.AreEqual(AssetDatabaseWindow.dbCurrentBuild, firstLoad.DatabaseVersion);
        Assert.HasCount(1, firstLoad.FileList);
        Assert.HasCount(1, firstLoad.Lines);
        Assert.HasCount(1, firstLoad.PlotUsages.Bools);

        // Mutate the first window's database (line text, clearing lists, favorite state).
        firstLoad.Lines[0].Line = "Mutated In Window 1";
        firstLoad.PlotUsages.Bools[0].IsFavorite = true;
        firstLoad.Clear();

        // Second caller hits the synchronous cache path and sees clean, unmutated data.
        var secondLoad = new AssetDB();
        Assert.IsTrue(AssetDBCache.TryPopulateFromCache(dbPath, MEGame.LE3, secondLoad));
        Assert.HasCount(1, secondLoad.FileList);
        Assert.HasCount(1, secondLoad.Lines);
        Assert.AreEqual("Original Line", secondLoad.Lines[0].Line);
        Assert.HasCount(1, secondLoad.PlotUsages.Bools);
        Assert.IsFalse(secondLoad.PlotUsages.Bools[0].IsFavorite);
    }

    [TestMethod]
    public async Task AssetDBCache_InvalidatesAutomaticallyWhenArchiveChangesOnDisk()
    {
        string dbPath = Path.Combine(_tempDir, "AssetDBLE2.zip");
        AssetDB v1 = CreateSampleDatabase(MEGame.LE2, "BioD_Nor.pcc", 500, 10);
        AssetDBPlotUpdater.SaveDatabaseArchive(MEGame.LE2, dbPath, v1);

        var loadedV1 = new AssetDB();
        Assert.IsTrue(AssetDBCache.TryPopulateFromCache(dbPath, MEGame.LE2, loadedV1));
        Assert.AreEqual("BioD_Nor.pcc", loadedV1.FileList[0].FileName);

        // Write an updated archive directly (simulating an external update) with a distinct timestamp & size.
        AssetDB v2 = CreateSampleDatabase(MEGame.LE2, "BioD_EndGm1.pcc", 501, 11);
        v2.FileList.Add(new FileNameDirKeyPair("BioD_EndGm2.pcc", 1));
        AssetDBPlotUpdater.SaveDatabaseArchive(MEGame.LE2, dbPath, v2);
        File.SetLastWriteTimeUtc(dbPath, DateTime.UtcNow.AddSeconds(5));

        var staleCheck = new AssetDB();
        Assert.IsFalse(AssetDBCache.TryPopulateFromCache(dbPath, MEGame.LE2, staleCheck));

        var loadedV2 = new AssetDB();
        await AssetDatabaseWindow.LoadDatabase(dbPath, MEGame.LE2, loadedV2, CancellationToken.None);
        Assert.HasCount(2, loadedV2.FileList);
        Assert.AreEqual("BioD_EndGm1.pcc", loadedV2.FileList[0].FileName);
        Assert.AreEqual("BioD_EndGm2.pcc", loadedV2.FileList[1].FileName);
    }

    [TestMethod]
    public async Task AssetDBCache_HandlesPerCallerCancellationWithoutBreakingOtherCallers()
    {
        string dbPath = Path.Combine(_tempDir, "AssetDBLE1.zip");
        AssetDB sample = CreateSampleDatabase(MEGame.LE1, "BIOA_STA00.pcc", 700, 42);
        AssetDBPlotUpdater.SaveDatabaseArchive(MEGame.LE1, dbPath, sample);
        AssetDBCache.Clear();

        using var cancelledCts = new CancellationTokenSource();
        cancelledCts.Cancel();

        var cancelledTarget = new AssetDB();
        var liveTarget = new AssetDB();
        Task tCancelled = AssetDatabaseWindow.LoadDatabase(dbPath, MEGame.LE1, cancelledTarget, cancelledCts.Token);
        Task tLive = AssetDatabaseWindow.LoadDatabase(dbPath, MEGame.LE1, liveTarget, CancellationToken.None);
        await Task.WhenAll(tCancelled, tLive);

        Assert.IsEmpty(cancelledTarget.FileList);
        Assert.HasCount(1, liveTarget.FileList);
        Assert.AreEqual("BIOA_STA00.pcc", liveTarget.FileList[0].FileName);
    }

    [STATestMethod]
    public void AssetDatabaseWindow_OpensWithoutHiddenD3DInit_AndLazilyPopulatesTabFilters()
    {
        typeof(Application).GetField("_resourceAssembly", BindingFlags.Static | BindingFlags.NonPublic)!
            .SetValue(null, typeof(AssetDatabaseWindow).Assembly);
        _ = Application.Current ?? new Application();
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Application.Current.Resources = (ResourceDictionary)Application.LoadComponent(
            new Uri("/LegendaryExplorer;component/AppResources.xaml", UriKind.Relative));
        ThemeManager.ApplyTheme(AppTheme.Dark);

        FieldInfo deferSaving = typeof(Settings).GetField("_deferSaving", BindingFlags.Static | BindingFlags.NonPublic)!;
        object previousDeferSaving = deferSaving.GetValue(null);
        var savedSettings = typeof(Settings).GetProperties(BindingFlags.Public | BindingFlags.Static)
            .Where(property => property.CanRead && property.CanWrite)
            .ToDictionary(property => property, property => property.GetValue(null));
        deferSaving.SetValue(null, true);

        AssetDatabaseWindow window = null;
        try
        {
            window = new AssetDatabaseWindow();
            var loadHandler = (RoutedEventHandler)typeof(AssetDatabaseWindow)
                .GetMethod("AssetDB_Loaded", BindingFlags.Instance | BindingFlags.NonPublic)!
                .CreateDelegate(typeof(RoutedEventHandler), window);
            window.Loaded -= loadHandler;
            window.Left = -10000;
            window.Top = -10000;
            window.ShowActivated = false;
            window.ShowInTaskbar = false;

            window.Show();
            window.UpdateLayout();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Render);

            // Hidden heavy preview controls on unselected tabs must remain unconstructed until used.
            Assert.IsNull(window.MeshRendererTab_MeshRenderer,
                "Hidden MeshRenderer must be lazily instantiated on demand.");
            Assert.IsNull(window.MaterialEditorExportLoader_Control,
                "Hidden MaterialEditorExportLoader must be lazily instantiated on demand.");
            Assert.IsNull(window.EmbeddedTextureViewerTab_EmbeddedTextureViewer,
                "Hidden TextureViewerExportLoader must be lazily instantiated on demand.");
            Assert.IsNull(window.BIKExternalExportLoaderTab_BIKExternalExportLoader,
                "Hidden BIKExternalExportLoader must be lazily instantiated on demand.");
            Assert.IsNull(window.SoundpanelWPF_ADB,
                "Hidden Soundpanel must be lazily instantiated on demand.");
            Assert.IsNull(window.GesturePreviewControl,
                "Hidden GesturePreviewExportLoader must be lazily instantiated on demand.");
            Assert.IsNull(window.MorphPreviewControl,
                "Hidden MorphPreviewControl must be lazily instantiated on demand.");

            // Remaining hidden 3D viewports on unselected tabs must defer Direct3D resource creation until visible.
            FieldInfo initiallyLoadedField = typeof(SceneRenderControl).GetField("InitiallyLoaded", BindingFlags.Instance | BindingFlags.NonPublic)!;
            Assert.IsFalse((bool)initiallyLoadedField.GetValue(window.AnimPreviewControl.SceneViewer)!,
                "Hidden AnimationPreviewControl viewport must not initialize D3D resources when opening on the Files tab.");
            Assert.IsFalse((bool)initiallyLoadedField.GetValue(window.VfxPreview.Viewport)!,
                "Hidden VfxPreviewControl viewport must not initialize D3D resources when opening on the Files tab.");

            // Verify lazy tab filter population on Materials (Tab 2) and Textures (Tab 4).
            window.CurrentGame = MEGame.LE3;
            window.CurrentDataBase.ContentDir.AddRange(["Unknown", "BioGame"]);
            window.CurrentDataBase.FileList.Add(new FileNameDirKeyPair("BioD_Test.pcc", 1));
            window.CurrentDataBase.Materials.Add(new MaterialRecord
            {
                MaterialName = "Mat_Test",
                ParentPackage = "Pkg",
                InstancedFullPath = "Pkg.Mat_Test",
                ClassName = "Material",
                MatSettings = [new MatSetting("TextureSampleParameter2D", "Diff", "Tex_Test")],
                Usages = [new MatUsage(0, 1, false)],
                UsedOn = ["StaticMesh"]
            });
            window.CurrentDataBase.Textures.Add(new TextureRecord
            {
                TextureName = "Tex_Test",
                ParentPackage = "Pkg",
                InstancedFullPath = "Pkg.Tex_Test",
                ClassName = "Texture2D",
                CFormat = "PF_DXT1",
                SizeX = 1024,
                SizeY = 1024,
                Usages = [new TextureUsage(0, 2, false, false)]
            });

            typeof(AssetDatabaseWindow).GetField("_materialFiltersDirty", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, true);
            typeof(AssetDatabaseWindow).GetField("_textureFiltersDirty", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, true);

            var tabs = (TabControl)window.FindName("MainTabControl");
            tabs.SelectedIndex = 2;
            window.UpdateLayout();
            Assert.Contains("StaticMesh", window.MaterialUsageFilters);

            tabs.SelectedIndex = 4;
            window.UpdateLayout();
            Assert.Contains("PF_DXT1", window.TextureTypeFilters);
            Assert.Contains("1024x1024", window.TextureSizeFilters);
        }
        finally
        {
            window?.Close();
            foreach ((System.Reflection.PropertyInfo property, object value) in savedSettings)
            {
                property.SetValue(null, value);
            }
            deferSaving.SetValue(null, previousDeferSaving);
        }
    }

    private static AssetDB CreateSampleDatabase(MEGame game, string fileName, int strRef, int plotId)
    {
        var db = new AssetDB(
            game,
            DateTime.UtcNow.ToString("O"),
            AssetDatabaseWindow.dbCurrentBuild,
            [new FileNameDirKeyPair(fileName, 1)],
            ["Unknown", "BioGame"])
        {
            Localization = MELocalization.INT
        };
        db.Lines.Add(new ConvoLine(strRef, "Shepard", "test_convo") { Line = "Original Line" });
        var plot = new PlotRecord(PlotRecordType.Bool, plotId);
        plot.Usages.Add(new PlotUsage(0, 10, false, PlotUsageContext.Conditional, 123));
        plot.Usages.Add(new PlotUsage(0, 11, false, PlotUsageContext.Conditional, 123));
        db.PlotUsages.Bools.Add(plot);
        return db;
    }
}
