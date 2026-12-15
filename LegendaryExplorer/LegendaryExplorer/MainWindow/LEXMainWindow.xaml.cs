using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using System.Windows.Shapes;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.SharedUI.Bases;
using LegendaryExplorer.Tools.PackageEditor;
using LegendaryExplorer.UnrealExtensions;
using LegendaryExplorer.Misc;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.Startup;
using LegendaryExplorerCore;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Helpers;
using System.Diagnostics;

namespace LegendaryExplorer.MainWindow
{
    /// <summary>
    /// Interaction logic for LEXMainWindow.xaml
    /// </summary>
    public partial class LEXMainWindow : Window
    {
        private const int WM_MOUSEHWHEEL = 0x020E;
        internal const int WheelDeltaStep = 120;
        private const long WheelAccumulatorResetMs = 300;
        private static readonly Duration PageSlideDuration = TimeSpan.FromMilliseconds(180);

        private ToolMenuPages toolPages;
        private int pageIndex;
        private HwndSource hwndSource;
        private IEasingFunction pageSlideEasing;
        private int verticalWheelRemainder;
        private int horizontalWheelRemainder;
        private long lastVerticalWheelTick;
        private long lastHorizontalWheelTick;

        public LEXMainWindow()
        {
            InitializeComponent();
            TaskbarIdentity.Attach(this);
            CustomWindowChrome.ApplyCustomChrome(this);
            DataContext = this;

            //Check that at least one game path is set. If none are, show the initial dialog.
            if (!Settings.MainWindow_CompletedInitialSetup ||
                (ME1Directory.DefaultGamePath == null && ME2Directory.DefaultGamePath == null &&
                 ME3Directory.DefaultGamePath == null && LegendaryExplorerCoreLibSettings.Instance.LEDirectory == null))
            {
                new InitialSetup().ShowDialog();
            }

            RefreshToolList();
            RefreshTaskbarPins();
            ToolSet.TaskbarPinsChanged += ToolSet_TaskbarPinsChanged;
            SourceInitialized += MainWindow_SourceInitialized;
            Closed += MainWindow_Closed;

#if DEBUG
            MaxWidth = 915;
            Width = MaxWidth;
#endif

            Task.Run(TLKLoader.LoadSavedTlkList);
        }

        public void TransitionFromSplashToMainWindow()
        {
            {
                Opacity = 1;
                Show();
                DPIAwareSplashScreen.DestroySplashScreen();
                DependencyCheck.CheckDependencies(this);
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, CustomWindowChrome.Prewarm);
                return;
            }
        }

        private void ToolSet_TaskbarPinsChanged(object sender, EventArgs e) => RefreshTaskbarPins();

        private void RefreshTaskbarPins() => pinnedToolTaskbar.setToolList(ToolSet.PinnedTools);

        private void MainWindow_SourceInitialized(object sender, EventArgs e)
        {
            hwndSource = PresentationSource.FromVisual(this) as HwndSource;
            hwndSource?.AddHook(WndProc);
        }

        private void MainWindow_Closed(object sender, EventArgs e)
        {
            ToolSet.TaskbarPinsChanged -= ToolSet_TaskbarPinsChanged;
            SourceInitialized -= MainWindow_SourceInitialized;
            hwndSource?.RemoveHook(WndProc);
            hwndSource = null;
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_MOUSEHWHEEL && ToolPagesViewport.IsMouseOver && toolPages != null)
            {
                int delta = unchecked((short)((wParam.ToInt64() >> 16) & 0xFFFF));
                if (delta != 0)
                {
                    long now = Environment.TickCount64;
                    if (now - lastHorizontalWheelTick > WheelAccumulatorResetMs) horizontalWheelRemainder = 0;
                    lastHorizontalWheelTick = now;

                    int detents = ConsumeWheelDetents(ref horizontalWheelRemainder, delta);
                    if (detents != 0)
                    {
                        ShowPage(GetTargetPageForHorizontalWheel(pageIndex, toolPages.PageCount, detents));
                    }
                    handled = true;
                }
            }
            return IntPtr.Zero;
        }

        private void Settings_Click(object sender, RoutedEventArgs e)
        {
            new SettingsWindow().Show();
        }

        private void NewEmptyPackage_Click(object sender, RoutedEventArgs e) =>
            OpenCreatedPackage(PackageEditorWindow.CreateNewPackage(this));

        private void NewLevelFile_Click(object sender, RoutedEventArgs e) =>
            OpenCreatedPackage(PackageEditorWindow.CreateNewLevelFile(this));

        private static void OpenCreatedPackage(string fileName)
        {
            if (fileName == null) return;
            var editor = new PackageEditorWindow();
            editor.Show();
            editor.LoadFile(fileName);
        }

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            RefreshToolList();
        }

        private void SearchButton_Click(object sender, RoutedEventArgs e)
        {
            SearchButton.Visibility = Visibility.Collapsed;
            SearchBorder.Visibility = Visibility.Visible;
            SearchBox.Focus();
            SearchBox.SelectAll();
        }

        private void CloseSearch_Click(object sender, RoutedEventArgs e)
        {
            SearchBox.Clear();
            CollapseSearch();
            SearchButton.Focus();
            e.Handled = true;
        }

        private void CollapseSearch()
        {
            if (!string.IsNullOrWhiteSpace(SearchBox.Text)) return;
            if (SearchBox.IsKeyboardFocusWithin)
            {
                Keyboard.ClearFocus();
            }
            SearchBorder.Visibility = Visibility.Collapsed;
            SearchButton.Visibility = Visibility.Visible;
        }

        private void MainWindow_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (SearchBorder.Visibility == Visibility.Visible && !SearchBorder.IsMouseOver
                && !CloseSearchButton.IsMouseOver
                && !pinnedToolTaskbar.IsMouseOver)
            {
                // Keep the results in place so this click can still open the tool under the pointer.
                // Taskbar interactions retain the search field so its shortcuts do not move before release.
                CollapseSearch();
            }
        }

        private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
            {
                SearchButton_Click(sender, e);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && SearchBorder.Visibility == Visibility.Visible)
            {
                CloseSearch_Click(sender, e);
            }
            else if (!SearchBox.IsKeyboardFocusWithin && e.Key is Key.PageDown or Key.PageUp)
            {
                ShowPage(pageIndex + (e.Key == Key.PageDown ? 1 : -1));
                e.Handled = true;
            }
        }

        private void MainWindow_Deactivated(object sender, EventArgs e)
        {
            if (!pinnedToolTaskbar.IsDragging) CollapseSearch();
        }

        private void RefreshToolList()
        {
            if (ToolPagesTrack == null || ToolSet.Items == null) return;
            verticalWheelRemainder = 0;
            horizontalWheelRemainder = 0;
            toolPages = new ToolMenuPages(ToolSet.Items, SearchBox.Text);
            RebuildToolPages();
            ShowPage(0, animate: false);
        }

        private void RebuildToolPages()
        {
            ToolPagesTrack.Children.Clear();
            for (int i = 0; i < toolPages.PageCount; i++)
            {
                var panel = new ToolPanel();
                panel.SetBinding(WidthProperty, new Binding(nameof(ActualWidth)) { Source = ToolPagesViewport });
                panel.setToolList(toolPages.GetPage(i));
                ToolPagesTrack.Children.Add(panel);
            }
        }

        private void ShowPage(int index, bool animate = true)
        {
            if (toolPages == null) return;
            int targetIndex = Math.Clamp(index, 0, toolPages.PageCount - 1);
            bool pageChanged = targetIndex != pageIndex;
            pageIndex = targetIndex;

            UpdatePageInteractivity();
            PreviousPageButton.IsEnabled = pageIndex > 0;
            NextPageButton.IsEnabled = pageIndex < toolPages.PageCount - 1;
            NoToolsHint.Visibility = toolPages.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            double targetX = GetPageOffsetX(pageIndex, ToolPagesViewport.ActualWidth);
            bool shouldAnimate = animate && pageChanged && ToolPagesViewport.ActualWidth > 0 && SystemParameters.ClientAreaAnimation;
            if (shouldAnimate)
            {
                if (pageSlideEasing == null)
                {
                    var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                    ease.Freeze();
                    pageSlideEasing = ease;
                }
                var slide = new DoubleAnimation
                {
                    To = targetX,
                    Duration = PageSlideDuration,
                    EasingFunction = pageSlideEasing
                };
                ToolPagesTransform.BeginAnimation(TranslateTransform.XProperty, slide, HandoffBehavior.SnapshotAndReplace);
            }
            else
            {
                SnapToCurrentPage();
            }
        }

        private void UpdatePageInteractivity()
        {
            for (int i = 0; i < ToolPagesTrack.Children.Count; i++)
            {
                if (ToolPagesTrack.Children[i] is not UIElement page) continue;
                bool isCurrent = i == pageIndex;
                page.IsHitTestVisible = isCurrent;
                KeyboardNavigation.SetTabNavigation(page, isCurrent ? KeyboardNavigationMode.Continue : KeyboardNavigationMode.None);
                KeyboardNavigation.SetDirectionalNavigation(page, isCurrent ? KeyboardNavigationMode.Continue : KeyboardNavigationMode.None);
                if (!isCurrent && page.IsKeyboardFocusWithin)
                {
                    Keyboard.ClearFocus();
                }
            }
        }

        private void SnapToCurrentPage()
        {
            ToolPagesTransform.BeginAnimation(TranslateTransform.XProperty, null);
            ToolPagesTransform.X = GetPageOffsetX(pageIndex, ToolPagesViewport.ActualWidth);
        }

        private void ToolPagesViewport_SizeChanged(object sender, SizeChangedEventArgs e) => SnapToCurrentPage();

        private void PreviousPage_Click(object sender, RoutedEventArgs e) => ShowPage(pageIndex - 1);
        private void NextPage_Click(object sender, RoutedEventArgs e) => ShowPage(pageIndex + 1);

        private void ToolPanel_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (e.Delta != 0 && toolPages != null)
            {
                long now = Environment.TickCount64;
                if (now - lastVerticalWheelTick > WheelAccumulatorResetMs) verticalWheelRemainder = 0;
                lastVerticalWheelTick = now;

                int detents = ConsumeWheelDetents(ref verticalWheelRemainder, e.Delta);
                if (detents != 0)
                {
                    ShowPage(GetTargetPageForVerticalWheel(pageIndex, toolPages.PageCount, detents));
                }
            }
            e.Handled = true;
        }

        internal static int GetTargetPageForVerticalWheel(int currentPage, int pageCount, int delta)
        {
            int maxPage = Math.Max(0, pageCount - 1);
            int clampedCurrent = Math.Clamp(currentPage, 0, maxPage);
            if (delta == 0 || maxPage == 0) return clampedCurrent;
            return Math.Clamp(clampedCurrent + (delta < 0 ? 1 : -1), 0, maxPage);
        }

        internal static int GetTargetPageForHorizontalWheel(int currentPage, int pageCount, int delta)
        {
            int maxPage = Math.Max(0, pageCount - 1);
            int clampedCurrent = Math.Clamp(currentPage, 0, maxPage);
            if (delta == 0 || maxPage == 0) return clampedCurrent;
            return Math.Clamp(clampedCurrent + (delta > 0 ? 1 : -1), 0, maxPage);
        }

        internal static int ConsumeWheelDetents(ref int remainder, int delta, int detentSize = WheelDeltaStep)
        {
            if (delta == 0 || detentSize <= 0) return 0;
            if ((remainder > 0 && delta < 0) || (remainder < 0 && delta > 0))
            {
                remainder = 0;
            }
            remainder += delta;
            int detents = remainder / detentSize;
            remainder %= detentSize;
            return detents;
        }

        internal static double GetPageOffsetX(int pageIndex, double viewportWidth)
        {
            if (pageIndex <= 0 || viewportWidth <= 0 || !double.IsFinite(viewportWidth)) return 0;
            return -pageIndex * viewportWidth;
        }

        private void MainWindow_PreviewDragOver(object sender, DragEventArgs e)
        {
            // Only handle files dragged in from outside; internal drags (e.g. taskbar pin reordering) pass through
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }

        private void MainWindow_PreviewDrop(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            e.Handled = true;
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;

            // Defer opening so the drag source (e.g. Windows Explorer) isn't blocked while the tool chooser dialog is open
            Dispatcher.BeginInvoke(() =>
            {
                // Coalesced files/manifests/folders are compiled or decompiled in place (like ME3Tweaks Mod Manager); everything else opens in a tool
                var remaining = CoalescedDropHandler.HandleDrop(files,
                    msg => MessageBox.Show(this, msg, "Coalesced", MessageBoxButton.OK, MessageBoxImage.Error));
                foreach (string file in remaining.Where(System.IO.File.Exists))
                {
                    CommandLineArgs.OpenFile(file);
                }
            });
        }

        private void SystemCommand_CanExecute(object sender, CanExecuteRoutedEventArgs e)
        {
            e.CanExecute = true;
        }

        /// <summary>
        /// If the main window is allowed to close - if a window is kept open this is set to false, which suppresses this window from also closing
        /// </summary>
        public static bool IsAllowedToClose;

        /// <summary>
        /// If the main window is allowed to close - if a window is kept open this is set to false, which suppresses this window from also closing
        /// </summary>
        private static bool IsCloseCommandExecuting;
        private static bool IsMainWindowTryingToClose;

        private void CloseCommand_Executed(object sender, ExecutedRoutedEventArgs e)
        {
            Close(); // Attempt to close the main window. This will trigger closing logic that can be aborted.
        }

        private void CloseSubWindows()
        {
            // CLOSES SUBWINDOWS
            Debug.WriteLine("CloseCommandExecuted");
            IsCloseCommandExecuting = true;
            IsAllowedToClose = true; // Reset - subwindows will handle this
            foreach (var w in Application.Current.Windows.OfType<Window>().ToList())
            {
                if (w == this)
                    continue; // We don't check on ourself
                w.Close();
            }

            IsCloseCommandExecuting = false;
        }

        private void MainWindow_Closing(object sender, CancelEventArgs e)
        {
            Debug.WriteLine("MainWindowClosing");

            if (!IsCloseCommandExecuting)
            {
                Debug.WriteLine("MainWindowClosingREALS");
                // Closed via middle click in taskbar
                CloseSubWindows();
            }
            
            e.Cancel = !IsAllowedToClose;
            IsMainWindowTryingToClose = false;
            Debug.WriteLine("MainWindowClosingEND " + !IsAllowedToClose);
        }

        private void MinimizeCommand_Executed(object sender, ExecutedRoutedEventArgs e)
        {
            SystemCommands.MinimizeWindow(this);
        }

        private void BackgroundMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left)
            {
                if (SearchBox.IsFocused)
                {
                    SearchBox.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
                }
                this.DragMove();
            }
        }

        private void MainWindow_Closing(object sender, ExecutedRoutedEventArgs e)
        {
        }
    }
}
