using System;
using System.Collections.Generic;
using System.CommandLine;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Forms.Integration;
using System.Windows.Threading;
using FontAwesome5;
using FontAwesome5.Extensions;
using LegendaryExplorer.GameInterop;
using LegendaryExplorer.MainWindow;
using LegendaryExplorer.Misc;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.SharedUI.PeregrineTreeView;
using LegendaryExplorer.Tools.CustomFilesManager;
using LegendaryExplorer.UserControls.ExportLoaderControls.ScriptEditor.IDE;
using LegendaryExplorerCore;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal.ObjectInfo;
using Piccolo;
using Serilog;
using MessageBox = LegendaryExplorer.SharedUI.ThemedMessageBox;

namespace LegendaryExplorer.Startup
{
    /// <summary>
    /// Contains the application bootup code
    /// </summary>
    public static partial class AppBoot
    {
        private static bool IsLoaded;
        private static Queue<string[]> Arguments;
        private static readonly object ArgumentsLock = new();
        private static RootCommand _cliHandler;

        /// <summary>
        /// Invoked during application startup
        /// </summary>
        public static void Startup(App app)
        {
            AppTypography.Initialize();
            app.Resources = (ResourceDictionary)Application.LoadComponent(new Uri("/LegendaryExplorer;component/AppResources.xaml", UriKind.Relative));

            string[] rawCommandLineArgs = Environment.GetCommandLineArgs();
            string[] initialArgs = rawCommandLineArgs.Length > 1 ? rawCommandLineArgs.Skip(1).ToArray() : Array.Empty<string>();
            bool isInitialPccOpen = App.IsInitialPccOpenRequest(rawCommandLineArgs);

            lock (ArgumentsLock)
            {
                Arguments = new Queue<string[]>();
            }

            // Prevent working directory from being locked if opened via file assoc
            // We must do this this way for single file support as it will otherwise return dll instead
            Directory.SetCurrentDirectory(Directory.GetParent(Process.GetCurrentProcess().MainModule.FileName).FullName);

            //Peregrine's Dispatcher (for WPF Treeview selecting on virtualized lists)
            DispatcherHelper.Initialize();

            //set up AppData Folder before loading settings
            if (!Directory.Exists(AppDirectories.AppDataFolder))
            {
                Directory.CreateDirectory(AppDirectories.AppDataFolder);
            }

            Settings.LoadSettings();
            SyntaxInfo.LoadFromSettings();
            PCanvas.InitialBackColorProvider = () => DarkThemePalette.Current?.Canvas ?? System.Drawing.Color.White;
            initCoreLib();

            // Start loading mod plot databases and prewarming the default Asset Database early on a background
            // thread for normal launches so it overlaps with main-window creation instead of starting afterward.
            Task earlyAssetDbPrewarm = !isInitialPccOpen ? StartPlotAndAssetDbPrewarm() : null;

            // Winforms setup
            System.Windows.Forms.Application.EnableVisualStyles();
            System.Windows.Forms.Application.SetCompatibleTextRenderingDefault(false);
            WindowsFormsHost.EnableWindowsFormsInterop();

            // WPF setup
            ContextMenuBehavior.EnableAlphabeticalSorting();
            ContextMenuIcons.Enable();
            ToolTipService.ShowDurationProperty.OverrideMetadata(typeof(DependencyObject), new FrameworkPropertyMetadata(int.MaxValue));
            //fixes bad WPF default. Users aren't going to not want to know what a button does just because it's disabled at the moment!
            ToolTipService.ShowOnDisabledProperty.OverrideMetadata(typeof(FrameworkElement), new FrameworkPropertyMetadata(true));
            //HDR color pickers preview colors as the Level Editor's viewport shows them
            SharedUI.Controls.ColorUtilities.HdrTonemapper = Tools.LevelEditor.Scene3D.FilmicTonemap.ToDisplayColor;

            //force fontawesome's icons into memory, so that it won't need to happen when the main window is opening 
            EFontAwesomeIcon.None.GetUnicode();

            // Apply theme based on settings
            ThemeManager.ApplyTheme();
            global::LE1GalaxyMapEditor.Theming.EditorMessageBox.ShowHandler = ThemedMessageBox.Show;

            // Physical core count via Win32 (~0.1ms) instead of WMI Win32_Processor (up to 1-2s).
            App.CoreCount = GetPhysicalProcessorCoreCount();

            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            app.Dispatcher.UnhandledException += App.OnDispatcherUnhandledException; //only start handling them after bootup

            if (isInitialPccOpen)
            {
                // When launched by double-clicking a .pcc while LEX is closed, show the tool selector
                // immediately without waiting for ToolSet or LEXMainWindow construction first.
                InvokeCliArgs(initialArgs);
            }

            ToolSet.Initialize();
            var mainWindow = new LEXMainWindow();
            app.MainWindow = mainWindow;
            app.ShutdownMode = ShutdownMode.OnMainWindowClose;
            IsLoaded = true;

            if (!isInitialPccOpen && initialArgs.Length > 0)
            {
                InvokeCliArgs(initialArgs);
            }

            while (TryDequeuePendingArgs(out string[] queuedArgs))
            {
                if (queuedArgs.Length > 0)
                {
                    InvokeCliArgs(queuedArgs);
                }
            }

            Window startupOpenedTool = Application.Current.Windows.OfType<Window>()
                .LastOrDefault(w => w != mainWindow && w.IsVisible);

            mainWindow.ShowMainWindow();

            GameController.InitializeMessageHook(mainWindow);

            startupOpenedTool?.RestoreAndBringToFront();

            StartPostBootWork(app, earlyAssetDbPrewarm);
        }

        private static void InvokeCliArgs(string[] args)
        {
            if (args == null || args.Length == 0)
            {
                return;
            }

            _cliHandler ??= CommandLineArgs.CreateCLIHandler();
            _cliHandler.InvokeAsync(args).GetAwaiter().GetResult();
        }

        private static bool TryDequeuePendingArgs(out string[] args)
        {
            lock (ArgumentsLock)
            {
                if (Arguments != null && Arguments.Count > 0)
                {
                    args = Arguments.Dequeue();
                    return true;
                }
            }

            args = null;
            return false;
        }

        private static Task StartPlotAndAssetDbPrewarm()
        {
            return Task.Run(async () =>
            {
                try
                {
                    var mpc1 = LegendaryExplorerCore.PlotDatabase.PlotDatabases.GetModPlotContainerForGame(MEGame.LE1);
                    if (mpc1.Mods.IsEmpty()) mpc1.LoadModsFromDisk(AppDirectories.AppDataFolder);
                    var mpc2 = LegendaryExplorerCore.PlotDatabase.PlotDatabases.GetModPlotContainerForGame(MEGame.LE2);
                    if (mpc2.Mods.IsEmpty()) mpc2.LoadModsFromDisk(AppDirectories.AppDataFolder);
                    var mpc3 = LegendaryExplorerCore.PlotDatabase.PlotDatabases.GetModPlotContainerForGame(MEGame.LE3);
                    if (mpc3.Mods.IsEmpty()) mpc3.LoadModsFromDisk(AppDirectories.AppDataFolder);
                    LegendaryExplorerCore.PlotDatabase.PlotDatabases.LoadAllUserPlotLabels(AppDirectories.AppDataFolder);

                    // Prewarm AssetDB only after mod plot databases and user plot labels are loaded.
                    await Tools.AssetDatabase.AssetDBCache.PrewarmDefaultDatabaseAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Early plot/AssetDB prewarm failed: {ex.Message}");
                }
            });
        }

        private static void StartPostBootWork(App app, Task earlyAssetDbPrewarm)
        {
            app.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => DevShellIntegration.RefreshAsync(app));

            var backgroundBootThread = new Thread(() =>
            {
                try
                {
#if !DEBUG
                    // We should only track things like this in release mode so we don't pollute our dataset
                    if (Settings.Global_Analytics_Enabled && Misc.Telemetry.APIKeys.HasAppCenterKey)
                    {
                        Microsoft.AppCenter.AppCenter.Start(Misc.Telemetry.APIKeys.AppCenterKey,
                            typeof(Microsoft.AppCenter.Analytics.Analytics), typeof(Microsoft.AppCenter.Crashes.Crashes));
                    }
#endif
                    // Ensure plot databases and default AssetDB finish prewarming before property DB prewarming
                    // competes for CPU and GC bandwidth.
                    (earlyAssetDbPrewarm ?? StartPlotAndAssetDbPrewarm()).GetAwaiter().GetResult();

                    // 08/13/2022 - Custom Class Inventory & Startup Files
                    CustomFilesManagerWindow.InventoryCustomAssetDirectories();
                    CustomFilesManagerWindow.InstallCustomStartupFiles();

                    // Prewarm lazy UnrealObjectInfo property databases in the background so opening
                    // the first package in any game avoids on-demand JSON parse latency.
                    PrewarmPropertyDatabases();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Background post-boot work failed: {ex.Message}");
                }
            })
            {
                IsBackground = true,
                Priority = ThreadPriority.BelowNormal,
                Name = "LEX PostBoot Prewarm"
            };
            backgroundBootThread.Start();
        }

        private static void PrewarmPropertyDatabases()
        {
            MEGame[] games =
            [
                MEGame.LE3,
                MEGame.LE2,
                MEGame.LE1,
                MEGame.ME3,
                MEGame.ME2,
                MEGame.ME1,
                MEGame.LMP,
                MEGame.UDK
            ];

            Parallel.ForEach(games,
                new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Math.Min(4, Environment.ProcessorCount / 2)) },
                game => _ = GlobalUnrealObjectInfo.GetClasses(game));
        }

        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool GetLogicalProcessorInformationEx(int relationshipType, IntPtr buffer, ref uint returnedLength);

        internal static int GetPhysicalProcessorCoreCount()
        {
            const int relationProcessorCore = 0;
            try
            {
                uint length = 0;
                GetLogicalProcessorInformationEx(relationProcessorCore, IntPtr.Zero, ref length);
                if (length > 0)
                {
                    IntPtr buffer = Marshal.AllocHGlobal((int)length);
                    try
                    {
                        if (GetLogicalProcessorInformationEx(relationProcessorCore, buffer, ref length))
                        {
                            int coreCount = 0;
                            long offset = 0;
                            while (offset < length)
                            {
                                // SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX begins with: int Relationship, uint Size
                                int size = Marshal.ReadInt32(buffer, (int)offset + sizeof(int));
                                if (size <= 0)
                                {
                                    break;
                                }
                                coreCount++;
                                offset += size;
                            }
                            if (coreCount > 0)
                            {
                                return coreCount;
                            }
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(buffer);
                    }
                }
            }
            catch
            {
                // Fall back below if Win32 API fails.
            }

            return Math.Max(2, Environment.ProcessorCount / 2);
        }

        private static void initCoreLib()
        {
#if DEBUG
            MemoryAnalyzer.IsTrackingMemory = true;
#endif
            static void packageSaveFailed(string message)
            {
                // I'm not sure if this requires ui thread since it's win32 but i'll just make sure
                Application.Current.Dispatcher.Invoke(() =>
                {
                    MessageBox.Show(message);
                });
            }
#if DEBUG
            // This makes LECLog messages go to the debug console.
            Log.Logger = CreateLogger();
#endif
            LegendaryExplorerCoreLib.InitLib(TaskScheduler.FromCurrentSynchronizationContext(), packageSaveFailed, Log.Logger, usePropertyDBLazyLoad: true);
            PackageSaver.PackageSaveReferenceWarningCallback = PackageSaveService.ConfirmReferenceIssues;
            PackageSaver.PackageSaveDuplicateWarningCallback = PackageSaveService.ConfirmDuplicateIssues;
            CoreLibSettingsBridge.MapSettingsIntoBridge();
            // Core encodes common LE audio itself; LEX's own encoder takes ME3, MP3 and other layouts and rates
            LegendaryExplorer.Audio.WwiseAudioEncoder.RegisterWithCore();


            // HACK!
            UDKDirectory.DefaultGamePath = "S:\\Milan\\UDK";

            PackageSaver.CheckME3Running = () =>
            {
                GameController.TryGetMEProcess(MEGame.ME3, out var me3Proc);
                return me3Proc != null;
            };
            PackageSaver.NotifyRunningTOCUpdateRequired = GameController.SendME3TOCUpdateMessage;
        }

#if DEBUG
        /// <summary>
        /// Creates an ILogger for ME3Tweaks Mod Manager. This does NOT assign it to the Log.Logger instance.
        /// </summary>
        /// <returns></returns>
        public static ILogger CreateLogger()
        {

            var loggerConfig = new LoggerConfiguration();
            loggerConfig = loggerConfig.WriteTo.Debug();
            return loggerConfig.CreateLogger();
        }
#endif

        /// <summary>
        /// Invoked when a second instance of Legendary Explorer is opened
        /// </summary>
        /// <param name="args"></param>
        public static void HandleDuplicateInstanceArgs(string[] args)
        {
            if (IsLoaded)
            {
                if (args == null || args.Length is 0)
                {
                    Application.Current?.Dispatcher.BeginInvoke(() => App.Instance?.MainWindow?.RestoreAndBringToFront());
                }
                else
                {
                    Application.Current?.Dispatcher.BeginInvoke(() => InvokeCliArgs(args));
                }
            }
            else
            {
                lock (ArgumentsLock)
                {
                    Arguments?.Enqueue(args ?? Array.Empty<string>());
                }
            }
        }
    }
}
