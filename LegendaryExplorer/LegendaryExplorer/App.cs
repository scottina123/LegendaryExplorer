using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime;
using System.Windows;
using System.Windows.Threading;
using LegendaryExplorer.Dialogs;
using LegendaryExplorer.MainWindow.Development;
using LegendaryExplorer.Misc;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.Startup;

namespace LegendaryExplorer
{
    /// <summary>
    /// Interaction logic for App.xaml
    /// </summary>
    public partial class App : Application
    {
        /// <summary>
        /// Application Entry Point.
        /// </summary>
        [STAThread]
        public static void Main()
        {
            // Headless lighting build: no UI, and independent of any running instance
            if (Lightmaps.Lightmass.LightmassBakeCli.IsInvocation(Environment.GetCommandLineArgs()))
            {
                Environment.Exit(Lightmaps.Lightmass.LightmassBakeCli.Run(Environment.GetCommandLineArgs()));
            }

            string[] commandLineArgs = Environment.GetCommandLineArgs();
            bool isRebuildAndLaunch = CommandLineArgs.IsRebuildAndLaunchRequest(commandLineArgs);

            try
            {
                if (!Directory.Exists(Misc.AppDirectories.AppDataFolder))
                {
                    Directory.CreateDirectory(Misc.AppDirectories.AppDataFolder);
                }
                ProfileOptimization.SetProfileRoot(Misc.AppDirectories.AppDataFolder);
                ProfileOptimization.StartProfile("LEXStartup.profile");
            }
            catch
            {
                // Multicore JIT profiling is strictly a best-effort startup optimization.
            }

            // Fast-path forwarding for --rebuild-and-launch when LEX is already running so we don't pay WPF startup cost.
            SingleInstance.SingleInstance preAcquiredSingleInstance = null;
            if (isRebuildAndLaunch)
            {
                preAcquiredSingleInstance = new SingleInstance.SingleInstance(Misc.AppDirectories.AppDataFolderName);
                if (!preAcquiredSingleInstance.IsFirstInstance)
                {
                    preAcquiredSingleInstance.PassArgumentsToFirstInstance(commandLineArgs.Skip(1).ToArray());
                    preAcquiredSingleInstance.Dispose();
                    return;
                }
            }

            TaskbarIdentity.InitializeProcess();

            if (!IsInitialPccOpenRequest(commandLineArgs) && !isRebuildAndLaunch)
            {
                DPIAwareSplashScreen.Show();
            }

            var app = new App { _singleInstance = preAcquiredSingleInstance };
            app.Startup += app.Application_Startup;
            app.Run();
        }

        private static bool IsInitialPccOpenRequest(string[] args)
        {
            for (int i = 1; i < args.Length; i++)
            {
                if ((args[i].Equals("-o", StringComparison.OrdinalIgnoreCase) || args[i].Equals("--open", StringComparison.OrdinalIgnoreCase))
                    && i + 1 < args.Length
                    && Path.GetExtension(args[i + 1]).Equals(".pcc", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        #region Application-wide variables
        public static Visibility IsDebugVisibility => IsDebug ? Visibility.Visible : Visibility.Collapsed;

#if DEBUG
        public static bool IsDebug => true;
#else
        public static bool IsDebug => false;
#endif

        public static int CoreCount;

        public static readonly DateTime BuildDateTime = GetBuildDateTime();

        private static DateTime GetBuildDateTime()
        {
#if DEBUG
            // Debug builds keep BuildInfo.cs unchanged to preserve incremental builds,
            // so read the latest write time of the compiled assemblies instead of the stale CompileTime constant.
            DateTime? latest = GetLatestAssemblyWriteTimeUtc(
            [
                typeof(App).Assembly.Location,
                typeof(LegendaryExplorerCore.LegendaryExplorerCoreLib).Assembly.Location,
                Environment.ProcessPath
            ]);
            if (latest.HasValue)
            {
                return latest.Value;
            }
#endif
            return new DateTime(CompileTime, DateTimeKind.Utc);
        }

        internal static DateTime? GetLatestAssemblyWriteTimeUtc(string[] paths)
        {
            if (paths == null) return null;
            DateTime latest = DateTime.MinValue;
            foreach (string path in paths)
            {
                try
                {
                    if (!string.IsNullOrEmpty(path) && File.Exists(path))
                    {
                        DateTime writeTime = File.GetLastWriteTimeUtc(path);
                        if (writeTime > latest) latest = writeTime;
                    }
                }
                catch
                {
                    // Ignore inaccessible paths
                }
            }
            return latest == DateTime.MinValue ? null : latest;
        }

        public static App Instance;

        #endregion

        private SingleInstance.SingleInstance _singleInstance;
        private RebuildLexWindow _standaloneRebuildWindow;

        private void ReleaseSingleInstance()
        {
            _singleInstance?.Dispose();
            _singleInstance = null;
        }

        // PLEASE KEEP GENERAL CODE NOT IN APP CLASS
        // (Only required overrides should be here)
        // BOOT CODE SHOULD BE IN APPBOOT.CS
        private void Application_Startup(object sender, StartupEventArgs e)
        {
            // Handle command line arguments that may be used for updater (if implemented) here, which must not be limited by the single instance
            // TODO: UPDATER (using JPATCH?)

            // Boot single instance
            _singleInstance ??= new SingleInstance.SingleInstance(Misc.AppDirectories.AppDataFolderName); // apart from official LEX builds, so both can run
            Current.Exit += (_, _) => ReleaseSingleInstance();

            if (_singleInstance.IsFirstInstance)
            {
                Instance = this;
                if (CommandLineArgs.IsRebuildAndLaunchRequest(e.Args))
                {
                    StartStandaloneRebuildAndLaunch();
                    return;
                }

                // Application bootup is handled in AppBoot class
                _singleInstance.ArgumentsReceived.Subscribe(OnInstanceInvoked);
                _singleInstance.ListenForArgumentsFromSuccessiveInstances();
                AppBoot.Startup(this);
            }
            else
            {
                // Arguments will be passed through on OnInstanceInvoked().
                _singleInstance.PassArgumentsToFirstInstance(e.Args);
                Shutdown(0);
            }
        }

        private void StartStandaloneRebuildAndLaunch()
        {
            AppTypography.Initialize();
            Resources = (ResourceDictionary)LoadComponent(new Uri("/LegendaryExplorer;component/AppResources.xaml", UriKind.Relative));
            Directory.SetCurrentDirectory(Directory.GetParent(Process.GetCurrentProcess().MainModule.FileName).FullName);
            Settings.LoadSettings();
            ThemeManager.ApplyTheme();

            _standaloneRebuildWindow = new RebuildLexWindow(ReleaseSingleInstance);
            MainWindow = _standaloneRebuildWindow;
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            Dispatcher.UnhandledException += OnDispatcherUnhandledException;

            _singleInstance.ArgumentsReceived.Subscribe(_ =>
                Dispatcher.BeginInvoke(() => _standaloneRebuildWindow?.RestoreAndBringToFront()));
            _singleInstance.ListenForArgumentsFromSuccessiveInstances();

            _standaloneRebuildWindow.Show();
        }

        /// <summary>
        /// Called when an unhandled exception occurs. This method can only be invoked after startup has completed. 
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e">Exception to process</param>
        internal static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            try
            {
                var eh = new ExceptionHandlerDialog(e.Exception);
                Window wpfActiveWindow = Current.Windows.OfType<Window>().FirstOrDefault(x => x.IsActive);
                if (wpfActiveWindow?.IsLoaded == true && PresentationSource.FromVisual(wpfActiveWindow) != null)
                {
                    eh.Owner = wpfActiveWindow;
                }

                eh.ShowDialog();
                e.Handled = eh.Handled;
            }
            catch
            {
                // Retry without owner - if owner window is in error state it will crash this dialog and the 
                // whole app will die instead
                var eh = new ExceptionHandlerDialog(e.Exception);
                eh.ShowDialog();
                e.Handled = eh.Handled;
            }
        }

        private static void OnInstanceInvoked(string[] args)
        {
            AppBoot.HandleDuplicateInstanceArgs(args);
        }
    }
}
