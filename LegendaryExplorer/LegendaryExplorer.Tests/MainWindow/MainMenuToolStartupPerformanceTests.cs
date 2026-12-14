using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using LegendaryExplorer.Misc;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.Startup;
using LegendaryExplorer.Tools.CoalescedEditor;
using LegendaryExplorer.Tools.LevelEditor;
using LegendaryExplorer.Tools.LevelEditor.Scene3D;
using LegendaryExplorer.Tools.PackageEditor;
using LegendaryExplorer.UserControls.ExportLoaderControls;
using LegendaryExplorer.UserControls.ExportLoaderControls.ScriptEditor.IDE;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Coalesced;
using LegendaryExplorerCore.Packages;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.MainWindow;

[TestClass]
[DoNotParallelize]
public class MainMenuToolStartupPerformanceTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [STATestMethod]
    public void CustomWindowChrome_Prewarm_PreloadsCaptionResources()
    {
        EnsureApplicationResources();

        CustomWindowChrome.Prewarm();

        FieldInfo resourcesField = typeof(CustomWindowChrome)
            .GetField("_captionChromeResources", BindingFlags.Static | BindingFlags.NonPublic)!;
        Assert.IsNotNull(resourcesField.GetValue(null),
            "CustomWindowChrome.Prewarm must preload CustomWindowChromeStyles.xaml before the first tool opens.");
    }

    [STATestMethod]
    public void PackageEditorWindow_DefersHiddenExportLoadersUntilPackageLoaded()
    {
        EnsureApplicationResources();
        SyntaxInfo.LoadFromSettings();

        PackageEditorWindow window = null;
        try
        {
            window = new PackageEditorWindow(submitTelemetry: false, enableRecents: false)
            {
                Left = -10000,
                Top = -10000,
                ShowActivated = false,
                ShowInTaskbar = false
            };

            window.Show();
            FlushDispatcher();

            Assert.IsNull(window.InterpreterTab_Interpreter,
                "Empty Package Editor must not construct InterpreterExportLoader on main menu launch.");
            Assert.IsNull(window.MeshRendererTab_MeshRenderer,
                "Empty Package Editor must not construct MeshRenderer on main menu launch.");
            Assert.IsNull(window.MorphEditorTab_MorphEditor,
                "Empty Package Editor must not construct BioMorphFaceEditor on main menu launch.");
            Assert.IsNull(window.ScriptTab_UnrealScriptIDE,
                "Empty Package Editor must not construct UnrealScriptIDE on main menu launch.");

            using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("LazyLoadersTest.pcc", MEGame.LE3);
            ExportEntry export = ExportCreator.CreateExport(package, "TestObj", "Object");
            window.LoadPackage(package, export.UIndex);
            FlushDispatcher();

            Assert.IsNotNull(window.InterpreterTab_Interpreter,
                "Loading a package must initialize the export loader tabs.");
            Assert.AreSame(window.InterpreterTab_Interpreter, window.FindName("InterpreterTab_Interpreter"),
                "Lazily registered export loaders must remain discoverable via FindName.");
            Assert.IsNotNull(window.MetadataTab_MetadataEditor);
            Assert.IsNotNull(window.BinaryInterpreterTab_BinaryInterpreter);

            typeof(UnrealPackageFile).GetProperty(nameof(IMEPackage.IsModified))!.SetValue(package, false);
        }
        finally
        {
            window?.Close();
        }
    }

    [STATestMethod]
    public void LevelEditor_DefersDirect3DInitializationWhileLandingPageIsShown()
    {
        EnsureApplicationResources();

        LevelEditor window = null;
        try
        {
            window = new LevelEditor
            {
                Left = -10000,
                Top = -10000,
                ShowActivated = false,
                ShowInTaskbar = false
            };

            window.Show();
            window.UpdateLayout();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Render);

            Assert.IsTrue(window.ShowLandingPage);
            var sceneViewer = (SceneRenderControl)window.FindName("SceneViewer")!;
            Assert.AreEqual(Visibility.Hidden, sceneViewer.Visibility,
                "SceneViewer must stay hidden behind the landing page so Direct3D does not initialize on launch.");

            FieldInfo initiallyLoadedField = typeof(SceneRenderControl)
                .GetField("InitiallyLoaded", BindingFlags.Instance | BindingFlags.NonPublic)!;
            Assert.IsFalse((bool)initiallyLoadedField.GetValue(sceneViewer)!,
                "Level Editor must defer Direct3D device and shader creation until a level is opened.");
        }
        finally
        {
            window?.Close();
        }
    }

    [STATestMethod]
    public void CoalescedEditorWindow_DefersSessionRestoreUntilAfterShow()
    {
        EnsureApplicationResources();

        string tempRoot = Path.Combine(Path.GetTempPath(), $"LEX_CoalescedStartupTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        CoalescedEditorWindow seedWindow = null;
        CoalescedEditorWindow restoredWindow = null;
        try
        {
            string coalPath = Path.Combine(tempRoot, "Coalesced.bin");
            using (var stream = File.Create(coalPath))
            {
                CoalescedConverter.CompileFromMemory(
                    new System.Collections.Generic.Dictionary<string, string>
                    {
                        ["BioEngine.xml"] = "<CoalesceAsset id=\"BioEngine\" name=\"BioEngine.ini\" source=\"..\\..\\BioGame\\Config\\BioEngine.ini\"><Sections/></CoalesceAsset>"
                    })
                    .CopyTo(stream);
            }

            string statePath = Path.Combine(tempRoot, "state.json");
            string profile = Path.Combine(tempRoot, "recents");

            seedWindow = new CoalescedEditorWindow(profile, statePath, restoreSession: false)
            {
                Left = -10000,
                Top = -10000,
                ShowActivated = false,
                ShowInTaskbar = false
            };
            seedWindow.Show();
            seedWindow.LoadCoalescedFile(coalPath);
            FlushDispatcher();
            seedWindow.Close();
            seedWindow = null;

            // Constructor must return immediately without synchronously reading saved .bin files.
            restoredWindow = new CoalescedEditorWindow(profile, statePath, restoreSession: true)
            {
                Left = -10000,
                Top = -10000,
                ShowActivated = false,
                ShowInTaskbar = false
            };
            Assert.IsEmpty(restoredWindow.OpenFiles,
                "Coalesced Editor constructor must defer saved-session file restoration until after the window shows.");

            restoredWindow.Show();
            FlushDispatcher();

            Assert.HasCount(1, restoredWindow.OpenFiles,
                "Deferred session restore must reopen saved coalesced files after the window is shown.");
        }
        finally
        {
            seedWindow?.Close();
            restoredWindow?.Close();
            try
            {
                if (Directory.Exists(tempRoot))
                {
                    Directory.Delete(tempRoot, recursive: true);
                }
            }
            catch
            {
                // Ignore transient temp cleanup locks.
            }
        }
    }

    [TestMethod]
    public void AppBoot_GetPhysicalProcessorCoreCount_ReturnsPositiveCountWithoutWmiDelay()
    {
        var sw = Stopwatch.StartNew();
        int cores = AppBoot.GetPhysicalProcessorCoreCount();
        sw.Stop();

        Assert.IsTrue(cores >= 1 && cores <= Environment.ProcessorCount,
            $"Expected physical core count in [1..{Environment.ProcessorCount}], got {cores}.");
        Assert.IsTrue(sw.ElapsedMilliseconds < 250,
            $"Physical core detection should be near-instant without WMI, took {sw.ElapsedMilliseconds} ms.");
    }

    [TestMethod]
    public async Task CommandLineArgs_PreopenPackage_WarmsCacheAndDisposesCleanlyOnCancel()
    {
        Task<IMEPackage> missingTask = CommandLineArgs.StartPreopenPackage(Path.Combine(Path.GetTempPath(), $"missing_{Guid.NewGuid():N}.pcc"));
        Assert.IsNull(await missingTask);

        string tempRoot = Path.Combine(Path.GetTempPath(), $"LEX_PreopenTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        string pccPath = Path.Combine(tempRoot, "PreopenSample.pcc");
        try
        {
            using (IMEPackage created = MEPackageHandler.CreateMemoryEmptyPackage(pccPath, MEGame.LE3))
            {
                ExportCreator.CreateExport(created, "PreopenObj", "Object");
                created.Save(pccPath);
            }

            Task<IMEPackage> preopenTask = CommandLineArgs.StartPreopenPackage(pccPath);
            IMEPackage preopened = await preopenTask;
            Assert.IsNotNull(preopened);
            Assert.AreEqual(MEGame.LE3, preopened.Game);

            CommandLineArgs.DisposePreopenedPackageAsync(preopenTask);
            Assert.IsFalse(MEPackageHandler.IsPackageInUse(pccPath),
                "Cancelling the tool selector must release the temporary preopen reference.");
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempRoot))
                {
                    Directory.Delete(tempRoot, recursive: true);
                }
            }
            catch
            {
                // Ignore transient temp cleanup locks.
            }
        }
    }

    private static void EnsureApplicationResources()
    {
        typeof(Application).GetField("_resourceAssembly", BindingFlags.Static | BindingFlags.NonPublic)!
            .SetValue(null, typeof(PackageEditorWindow).Assembly);
        _ = Application.Current ?? new Application();
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Application.Current.Resources = (ResourceDictionary)Application.LoadComponent(
            new Uri("/LegendaryExplorer;component/AppResources.xaml", UriKind.Relative));
        ThemeManager.ApplyTheme(AppTheme.Dark);
    }

    private static void FlushDispatcher()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }
}
