using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using LegendaryExplorer.Libraries;
using LegendaryExplorer.MainWindow;
using LegendaryExplorer.Misc;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.SharedUI.Interfaces;
using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorer.ToolsetDev.MemoryAnalyzer;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Packages;
using Microsoft.AppCenter.Analytics;
using ThemedMessageBox = LegendaryExplorer.SharedUI.ThemedMessageBox;

namespace LegendaryExplorer.SharedUI.Bases
{
    /// <summary>
    /// Window subclass that allows the window to operate on a single package, and subscribe to package updates for that package.
    /// </summary>
    public abstract class WPFBase : NotifyPropertyChangedWindowBase, IPackageUser, IBusyUIHost
    {
        private IMEPackage pcc;
        /// <summary>
        /// Currently loaded Package file, if any.
        /// </summary>
        public IMEPackage Pcc
        {
            get => pcc;
            private set
            {
                if (SetProperty(ref pcc, value))
                {
                    AssetDbFileUpdateStatus = null;
                    OnPropertyChanged(nameof(CurrentPackageFilePath));
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        public string CurrentPackageFilePath => Pcc?.FilePath;

        private string _assetDbFileUpdateStatus;
        public string AssetDbFileUpdateStatus
        {
            get => _assetDbFileUpdateStatus;
            set => SetProperty(ref _assetDbFileUpdateStatus, value);
        }

        public ICommand OpenCurrentFileLocationCommand { get; }
        public ICommand CopyCurrentFileNameCommand { get; }
        public ICommand UpdateAssetDBForFileCommand { get; }

        /// <param name="followAppTheme">Upstream's switch for windows that style themselves. Fork: unused, since the fork's own dark mode
        /// (NotifyPropertyChangedWindowBase) themes every window</param>
        protected WPFBase(string memoryTrackerName, bool submitTelemetry = true, bool followAppTheme = true)
        {
            OpenCurrentFileLocationCommand = new GenericCommand(OpenCurrentFileLocation, CanOpenCurrentFileLocation);
            CopyCurrentFileNameCommand = new GenericCommand(CopyCurrentFileName, CanCopyCurrentFileName);
            UpdateAssetDBForFileCommand = new GenericCommand(UpdateAssetDatabaseForCurrentFile, CanUpdateAssetDBForFile);
            MemoryAnalyzer.AddTrackedMemoryItem(new MemoryAnalyzerObjectExtended($"[{nameof(WPFBase)}] {memoryTrackerName}", new WeakReference(this)));
            if (submitTelemetry)
            {
                Analytics.TrackEvent("Opened tool", new Dictionary<string, string>
                {
                    {"Toolname", memoryTrackerName}
                });
            }

            Closing += WPFBase_Closing;
            Closed += WPFBase_Closed;
        }

        private IMEPackage queuedPackage;

        /// <summary>
        /// Queues <paramref name="package"/> for loading once this window has loaded, retaining a reference so a caller
        /// that disposes its own handle before <c>Loaded</c> fires does not evict the package from <see cref="MEPackageHandler"/>'s cache.
        /// </summary>
        protected void QueuePackageForLoad(IMEPackage package)
        {
            ReleaseQueuedPackage();
            queuedPackage = package;
            package?.RegisterUse();
        }

        protected bool HasQueuedPackage => queuedPackage is not null;

        /// <summary>
        /// Runs <paramref name="load"/> on the queued package, then releases the queued reference so the window's own
        /// <see cref="RegisterPackage(IMEPackage)"/> registration (if any) is the sole remaining reference from this window.
        /// </summary>
        protected void LoadQueuedPackage(Action<IMEPackage> load)
        {
            if (queuedPackage is not { } package) return;
            queuedPackage = null;
            try
            {
                load(package);
            }
            finally
            {
                package.Dispose();
            }
        }

        /// <summary>Async counterpart to <see cref="LoadQueuedPackage(Action{IMEPackage})"/>.</summary>
        protected async Task LoadQueuedPackageAsync(Func<IMEPackage, Task> load)
        {
            if (queuedPackage is not { } package) return;
            queuedPackage = null;
            try
            {
                await load(package);
            }
            finally
            {
                package.Dispose();
            }
        }

        private void ReleaseQueuedPackage()
        {
            if (queuedPackage is { } package)
            {
                queuedPackage = null;
                package.Dispose();
            }
        }

        private void WPFBase_Closed(object sender, EventArgs e)
        {
            Closed -= WPFBase_Closed;
            ReleaseQueuedPackage();
        }

        private void WPFBase_Closing(object sender, CancelEventArgs e)
        {
            if (pcc is { IsModified: true } && pcc.Users.Count == 1)
            {
                this.RestoreAndBringToFront();
                string closeTarget = string.IsNullOrWhiteSpace(Title) ? "this window" : Title;
                if (MessageBoxResult.No == ThemedMessageBox.Show(this, $"{Path.GetFileName(pcc.FilePath)} has unsaved changes. Do you really want to close {closeTarget}?", "Unsaved changes", MessageBoxButton.YesNo, MessageBoxImage.Warning))
                {
                    LEXMainWindow.IsAllowedToClose = false; // Do not let main window close at this time
                    e.Cancel = true;
                    return;
                }
            }

            // This could be optimized by making it only do it when all windows are closed. But this is probably fine.
            TreeViewEntry.ClearCache();

            DataContext = null; //Remove all binding sources
            Closing -= WPFBase_Closing;
        }

        /// <summary>
        /// Registers use of an already open package. Releases the existing one, if any.
        /// This is the same as LoadMEPackage, but the package is already loaded
        /// </summary>
        /// <param name="package"></param>
        protected void RegisterPackage(IMEPackage package)
        {
            UnLoadMEPackage();
            Pcc = MEPackageHandler.OpenMEPackage(package, this);
        }

        /// <summary>
        /// Loads a package into this window from the specified filepath. If you already have a package object, consider using <see cref="RegisterPackage(IMEPackage)"/> instead.
        /// </summary>
        /// <param name="filePath">Filepath of package to open</param>
        protected void LoadMEPackage(string filePath)
        {
            UnLoadMEPackage();
            Pcc = MEPackageHandler.OpenMEPackage(filePath, this);
        }

        /// <summary>
        /// Registers use of <paramref name="loadedPackage"/>, a package another tool has open, or loads <paramref name="filePath"/> when it's null.
        /// This is to support in-memory packages that do not exist on disk.
        /// </summary>
        protected void LoadMEPackage(string filePath, IMEPackage loadedPackage)
        {
            if (loadedPackage is null) LoadMEPackage(filePath);
            else RegisterPackage(loadedPackage);
        }

        protected void LoadMEPackage(Stream stream, string associatedFilePath = null)
        {
            UnLoadMEPackage();
            Pcc = MEPackageHandler.OpenMEPackageFromStream(stream, associatedFilePath, user: this);
        }

        protected void UnLoadMEPackage()
        {
            pcc?.Release(this);
            Pcc = null;
        }

        private bool CanOpenCurrentFileLocation()
        {
            return !string.IsNullOrWhiteSpace(CurrentPackageFilePath) && File.Exists(CurrentPackageFilePath);
        }

        private void OpenCurrentFileLocation()
        {
            if (!string.IsNullOrWhiteSpace(CurrentPackageFilePath))
            {
                DirectoryMemory.RememberExplorerLocation($"{GetType().Name}.OpenCurrentFileLocation", CurrentPackageFilePath);
                LegendaryExplorerCoreUtilities.OpenAndSelectFileInExplorer(CurrentPackageFilePath);
            }
        }

        private bool CanCopyCurrentFileName()
        {
            return !string.IsNullOrWhiteSpace(CurrentPackageFilePath);
        }

        private void CopyCurrentFileName()
        {
            if (!string.IsNullOrWhiteSpace(CurrentPackageFilePath))
            {
                Clipboard.SetText(Path.GetFileName(CurrentPackageFilePath));
            }
        }

        protected virtual bool CanUpdateAssetDBForFile() =>
            !IsBusy && Pcc != null && AssetDBFileUpdater.IsSupportedGame(Pcc.Game);

        private async void UpdateAssetDatabaseForCurrentFile()
        {
            if (!CanUpdateAssetDBForFile())
            {
                return;
            }

            string status = await AssetDBFileUpdateUI.UpdateForPackageAsync(
                this,
                Pcc,
                SetBusy,
                EndBusy,
                text => BusyText = text);
            if (!string.IsNullOrEmpty(status))
            {
                AssetDbFileUpdateStatus = status;
            }
        }

        void IWeakPackageUser.HandleUpdate(List<PackageUpdate> updates)
        {
            IntPtr originalForegroundWindow = WindowsAPI.GetForegroundRootOwnerWindow();
            IntPtr windowHandle = new WindowInteropHelper(this).Handle;

            try
            {
                HandleUpdate(updates);
            }
            finally
            {
                if (originalForegroundWindow != IntPtr.Zero
                    && originalForegroundWindow != windowHandle
                    && WindowsAPI.GetForegroundRootOwnerWindow() == windowHandle)
                {
                    WindowsAPI.SetForegroundWindow(originalForegroundWindow);
                }
            }
        }

        public abstract void HandleUpdate(List<PackageUpdate> updates);

        private EventHandler wpfClosed;
        public void RegisterClosed(Action handler)
        {
            wpfClosed = (obj, args) =>
            {
                handler();
                pcc = null;
            };
            Closed += wpfClosed;
        }

        public void ReleaseUse()
        {
            Closed -= wpfClosed;
            wpfClosed = null;
        }

        public static bool IsOpenInExisting<T>(string filePath) where T : WPFBase
        {
            foreach (IMEPackage pcc in MEPackageHandler.PackagesInTools)
            {
                if (pcc.FilePath == filePath && pcc.Users.OfType<T>().Any())
                {
                    return true;
                }
            }
            return false;
        }

        public static bool GetExistingToolInstance<T>(string filePath, [NotNullWhen(true)] out T tool) where T : WPFBase
        {
            foreach (IMEPackage pcc in MEPackageHandler.PackagesInTools)
            {
                if (pcc.FilePath == filePath)
                {
                    foreach (T user in pcc.Users.OfType<T>())
                    {
                        tool = user;
                        return true;
                    }
                }
            }
            tool = null;
            return false;
        }

        public void HandleSaveStateChange(bool isSaving)
        {
            if (isSaving)
            {
                SetBusy("Saving");
            }
            else
            {
                EndBusy();
            }
        }

        /// <summary>
        /// If the loaded package is an ME-game package (not UDK or other game)
        /// </summary>
        /// <returns></returns>
        public bool IsLoadedPackageME() => Pcc?.Game.IsMEGame() == true;

        /// <summary>
        /// Gets status bar text that displays the filename, the installation location, and if it is the highest mounted version of the file
        /// </summary>
        /// <returns></returns>
        public string GetStatusBarText(bool includeMountWarning = true)
        {
            if (Pcc == null || Pcc.FilePath == null) // FilePath will be null if loaded from stream and not passed a name
                return null;
            string fileName = Path.GetFileName(Pcc.FilePath);
            string notHighestMountedWarning = "";
            MEDirectories.GetLocationDescriptor(Pcc.FilePath, Pcc.Game, out var descriptor);

            if (includeMountWarning && PackageMountStatus.GetOverridingFilePath(Pcc) != null)
            {
                notHighestMountedWarning = PackageMountStatus.WarningText;
            }
            string statusBarText = $"{fileName}  ( {descriptor} )  {notHighestMountedWarning}";
            return statusBarText;
        }

        #region Busy variables

        private bool _isBusy;

        public bool IsBusy
        {
            get => _isBusy;
            set => SetProperty(ref _isBusy, value);
        }

        private bool _isBusyTaskbar;

        public bool IsBusyTaskbar
        {
            get => _isBusyTaskbar;
            set => SetProperty(ref _isBusyTaskbar, value);
        }

        private string _busyText;

        public string BusyText
        {
            get => _busyText;
            set => SetProperty(ref _busyText, value);
        }

        public virtual void SetBusy(string text = null)
        {
            BusyText = text;
            IsBusy = true;
        }
        public virtual void EndBusy()
        {
            IsBusy = false;
        }

        #endregion
    }
}
