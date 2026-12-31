using System;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using LegendaryExplorer.Misc;
using LegendaryExplorer.SharedUI.Controls;
using LegendaryExplorer.UserControls.ExportLoaderControls.ScriptEditor;
using LegendaryExplorer.UserControls.ExportLoaderControls.ScriptEditor.IDE;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.SharedUI;

[TestClass]
[DoNotParallelize]
public class BusyIndicatorProgressBarThemeTests
{
    private static readonly Color DarkAccentBlue = Color.FromRgb(0x00, 0x7A, 0xCC);
    private static readonly Color ModernDarkHighlightBlue = Color.FromRgb(0x24, 0x3E, 0x4B);
    private static readonly Color AeroDefaultGreen = Color.FromRgb(0x06, 0xB0, 0x25);

    private static void EnsureApplicationResources()
    {
        typeof(Application).GetField("_resourceAssembly", BindingFlags.Static | BindingFlags.NonPublic)!
            .SetValue(null, typeof(App).Assembly);
        _ = Application.Current ?? new Application();
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Application.Current.Resources = (ResourceDictionary)Application.LoadComponent(
            new Uri("/LegendaryExplorer;component/AppResources.xaml", UriKind.Relative));
    }

    private static Window ShowOffscreen(FrameworkElement content)
    {
        var window = new Window
        {
            Content = content,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -10000,
            Top = -10000,
            Width = 300,
            Height = 200,
            ShowActivated = false,
            ShowInTaskbar = false
        };
        window.Show();
        FlushDispatcher();
        return window;
    }

    private static void FlushDispatcher()
    {
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Render);
    }

    private static ProgressBar GetPartProgressBar(BusyIndicator indicator)
    {
        indicator.ApplyTemplate();
        var progressBar = indicator.Template.FindName(BusyIndicator.PART_ProgressBar, indicator) as ProgressBar;
        Assert.IsNotNull(progressBar, "BusyIndicator template must contain PART_ProgressBar.");
        return progressBar;
    }

    private static Color GetSolidColor(Brush brush)
    {
        Assert.IsInstanceOfType<SolidColorBrush>(brush);
        return ((SolidColorBrush)brush).Color;
    }

    private sealed class ProgressViewModel
    {
        public int BusyProgressBarMax { get; set; } = 200;
        public int BusyProgressBarValue { get; set; } = 50;
        public bool BusyProgressIndeterminate { get; set; }
    }

    [STATestMethod]
    public void BusyIndicatorCustomProgressBarStyleWithoutBasedOnUsesDarkThemeBlue()
    {
        EnsureApplicationResources();

        foreach ((AppTheme theme, Color expectedForeground) in new[]
                 {
                     (AppTheme.Dark, DarkAccentBlue),
                     (AppTheme.ModernDark, ModernDarkHighlightBlue)
                 })
        {
            ThemeManager.ApplyTheme(theme);

            var customStyle = new Style(typeof(ProgressBar));
            customStyle.Setters.Add(new Setter(ProgressBar.MaximumProperty, new Binding(nameof(ProgressViewModel.BusyProgressBarMax))));
            customStyle.Setters.Add(new Setter(ProgressBar.ValueProperty, new Binding(nameof(ProgressViewModel.BusyProgressBarValue))));
            customStyle.Setters.Add(new Setter(ProgressBar.IsIndeterminateProperty, new Binding(nameof(ProgressViewModel.BusyProgressIndeterminate))));
            customStyle.Setters.Add(new Setter(FrameworkElement.HeightProperty, 14d));
            customStyle.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(5, 0, 5, 5)));

            var indicator = new BusyIndicator
            {
                DataContext = new ProgressViewModel(),
                IsBusy = true,
                ProgressBarStyle = customStyle
            };

            Window window = ShowOffscreen(indicator);
            try
            {
                ProgressBar bar = GetPartProgressBar(indicator);
                Assert.AreEqual(expectedForeground, GetSolidColor(bar.Foreground),
                    $"{theme}: BusyIndicator ProgressBarStyle without BasedOn must use dark theme blue instead of Aero green.");
                Assert.AreNotEqual(AeroDefaultGreen, GetSolidColor(bar.Foreground));
                Assert.AreEqual(200d, bar.Maximum);
                Assert.AreEqual(50d, bar.Value);
                Assert.IsFalse(bar.IsIndeterminate);
                Assert.AreEqual(14d, bar.Height);
                Assert.AreEqual(new Thickness(5, 0, 5, 5), bar.Margin);
            }
            finally
            {
                window.Close();
            }
        }
    }

    [STATestMethod]
    public void BusyIndicatorProgressBarStyleUpdatesAcrossLiveThemeSwitches()
    {
        EnsureApplicationResources();
        ThemeManager.ApplyTheme(AppTheme.Light);

        // Simulate a style that captured Light mode's {StaticResource {x:Type ProgressBar}} at XAML load time.
        var lightBaseStyle = Application.Current.TryFindResource(typeof(ProgressBar)) as Style;
        Assert.IsNotNull(lightBaseStyle, "LightTheme.xaml should provide a tracked ProgressBar style.");

        var staticBasedOnStyle = new Style(typeof(ProgressBar), lightBaseStyle);
        staticBasedOnStyle.Setters.Add(new Setter(FrameworkElement.HeightProperty, 15d));

        var noBasedOnStyle = new Style(typeof(ProgressBar));
        noBasedOnStyle.Setters.Add(new Setter(FrameworkElement.HeightProperty, 14d));

        var indicatorWithBasedOn = new BusyIndicator { IsBusy = true, ProgressBarStyle = staticBasedOnStyle };
        var indicatorWithoutBasedOn = new BusyIndicator { IsBusy = true, ProgressBarStyle = noBasedOnStyle };
        var indicatorDefault = new BusyIndicator { IsBusy = true };

        var panel = new StackPanel();
        panel.Children.Add(indicatorWithBasedOn);
        panel.Children.Add(indicatorWithoutBasedOn);
        panel.Children.Add(indicatorDefault);

        Window window = ShowOffscreen(panel);
        try
        {
            ProgressBar barWithBasedOn = GetPartProgressBar(indicatorWithBasedOn);
            ProgressBar barWithoutBasedOn = GetPartProgressBar(indicatorWithoutBasedOn);
            ProgressBar barDefault = GetPartProgressBar(indicatorDefault);

            ThemeManager.ApplyTheme(AppTheme.Dark);
            FlushDispatcher();

            Assert.AreEqual(DarkAccentBlue, GetSolidColor(barWithBasedOn.Foreground));
            Assert.AreEqual(DarkAccentBlue, GetSolidColor(barWithoutBasedOn.Foreground));
            Assert.AreEqual(DarkAccentBlue, GetSolidColor(barDefault.Foreground));
            Assert.AreEqual(15d, barWithBasedOn.Height);
            Assert.AreEqual(14d, barWithoutBasedOn.Height);

            ThemeManager.ApplyTheme(AppTheme.ModernDark);
            FlushDispatcher();

            Assert.AreEqual(ModernDarkHighlightBlue, GetSolidColor(barWithBasedOn.Foreground));
            Assert.AreEqual(ModernDarkHighlightBlue, GetSolidColor(barWithoutBasedOn.Foreground));
            Assert.AreEqual(ModernDarkHighlightBlue, GetSolidColor(barDefault.Foreground));

            ThemeManager.ApplyTheme(AppTheme.Light);
            FlushDispatcher();

            Assert.AreNotEqual(DarkAccentBlue, GetSolidColor(barWithBasedOn.Foreground));
            Assert.AreNotEqual(DarkAccentBlue, GetSolidColor(barWithoutBasedOn.Foreground));
        }
        finally
        {
            window.Close();
        }
    }

    [STATestMethod]
    public void ScriptEditorProgressBarUsesDarkThemeBlue()
    {
        EnsureApplicationResources();
        SyntaxInfo.LoadFromSettings();
        ThemeManager.ApplyTheme(AppTheme.Dark);

        var scriptIde = new UnrealScriptIDE();
        Window window = ShowOffscreen(scriptIde);
        try
        {
            var busyIndicator = scriptIde.Content as BusyIndicator;
            Assert.IsNotNull(busyIndicator, "UnrealScriptIDE root content should be a BusyIndicator.");

            ProgressBar bar = GetPartProgressBar(busyIndicator);
            Assert.AreEqual(DarkAccentBlue, GetSolidColor(bar.Foreground),
                "Script Editor loading bar must be blue in Dark mode.");

            ThemeManager.ApplyTheme(AppTheme.ModernDark);
            FlushDispatcher();
            Assert.AreEqual(ModernDarkHighlightBlue, GetSolidColor(bar.Foreground),
                "Script Editor loading bar must update to Modern Dark blue.");
        }
        finally
        {
            window.Close();
        }
    }

    [STATestMethod]
    public void PlainAndTemplatedProgressBarsUseDarkThemeBlue()
    {
        EnsureApplicationResources();

        foreach ((AppTheme theme, Color expectedForeground) in new[]
                 {
                     (AppTheme.Dark, DarkAccentBlue),
                     (AppTheme.ModernDark, ModernDarkHighlightBlue)
                 })
        {
            ThemeManager.ApplyTheme(theme);

            var plainBar = new ProgressBar { IsIndeterminate = true, Height = 12 };
            var templatedHost = new ContentPresenter
            {
                Content = new object(),
                ContentTemplate = new DataTemplate
                {
                    VisualTree = new FrameworkElementFactory(typeof(ProgressBar))
                }
            };

            var panel = new StackPanel();
            panel.Children.Add(plainBar);
            panel.Children.Add(templatedHost);

            Window window = ShowOffscreen(panel);
            try
            {
                templatedHost.ApplyTemplate();
                var templatedBar = VisualTreeHelper.GetChild(templatedHost, 0) as ProgressBar;
                Assert.IsNotNull(templatedBar);

                Assert.AreEqual(expectedForeground, GetSolidColor(plainBar.Foreground), $"{theme}: plain ProgressBar");
                Assert.AreEqual(expectedForeground, GetSolidColor(templatedBar.Foreground), $"{theme}: templated ProgressBar");
            }
            finally
            {
                window.Close();
            }
        }
    }
}
