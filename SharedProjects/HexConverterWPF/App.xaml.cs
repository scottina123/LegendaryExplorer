using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace HexConverter
{
    public partial class App : Application
    {
        private const int DwmUseImmersiveDarkModeAttribute = 20;
        private const int DwmUseImmersiveDarkModeAttributeBefore20H1 = 19;
        private const int DwmCloakAttribute = 13;
        private static bool _isDarkTheme = true;

        protected override void OnStartup(StartupEventArgs e)
        {
            string theme = ResolveTheme(e.Args);
            _isDarkTheme = !string.Equals(theme, "Light", StringComparison.OrdinalIgnoreCase);
            Resources.MergedDictionaries[0] = new ResourceDictionary
            {
                Source = new Uri($"/HexConverter;component/Themes/HexConverter.{theme}.xaml", UriKind.Relative)
            };

            base.OnStartup(e);

            // Create and theme the native window while it is still hidden, so its
            // first visible frame already uses the selected palette.
            MainWindow = new MainWindow();
            new WindowInteropHelper(MainWindow).EnsureHandle();
            MainWindow.Show();
        }

        private static string ResolveTheme(string[] args)
        {
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (string.Equals(args[i], "--theme", StringComparison.OrdinalIgnoreCase))
                {
                    return NormalizeTheme(args[i + 1]);
                }
            }

            try
            {
                string settingsPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "LegendaryExplorerFork", "appsettings.json"); // AppDirectories.AppDataFolderName in LegendaryExplorer
                if (File.Exists(settingsPath))
                {
                    using JsonDocument settings = JsonDocument.Parse(File.ReadAllText(settingsPath));
                    if (settings.RootElement.TryGetProperty("global_theme", out JsonElement value))
                    {
                        return NormalizeTheme(value.GetString());
                    }
                }
            }
            catch
            {
                // Parent settings are optional; malformed or inaccessible JSON must not block launch.
            }

            return "Dark";
        }

        private static string NormalizeTheme(string theme) => theme?.ToLowerInvariant() switch
        {
            "light" => "Light",
            "moderndark" => "ModernDark",
            _ => "Dark"
        };

        public static void ApplyNativeTheme(Window window)
        {
            if (window == null)
            {
                return;
            }

            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero)
            {
                return;
            }

            HideUntilContentRendered(window, hwnd);

            // WPF can display the HWND's clear colour before its first content frame.
            if (window.Background is SolidColorBrush background && HwndSource.FromHwnd(hwnd)?.CompositionTarget is HwndTarget target)
            {
                target.BackgroundColor = background.Color;
            }

            int useDarkMode = _isDarkTheme ? 1 : 0;
            if (DwmSetWindowAttribute(hwnd, DwmUseImmersiveDarkModeAttribute, ref useDarkMode, sizeof(int)) != 0)
            {
                DwmSetWindowAttribute(hwnd, DwmUseImmersiveDarkModeAttributeBefore20H1, ref useDarkMode, sizeof(int));
            }
        }

        private static void HideUntilContentRendered(Window window, IntPtr hwnd)
        {
            // Setting the clear colour alone cannot stop DWM showing the native
            // surface before WPF has submitted its first themed content frame.
            int cloak = 1;
            bool cloaked = DwmSetWindowAttribute(hwnd, DwmCloakAttribute, ref cloak, sizeof(int)) == 0;
            double opacity = window.Opacity;
            if (!cloaked) window.Opacity = 0;

            EventHandler rendered = null;
            EventHandler closed = null;
            void Detach()
            {
                window.ContentRendered -= rendered;
                window.Closed -= closed;
            }

            rendered = (_, _) =>
            {
                Detach();
                // Wait for the submitted surface to reach DWM before revealing it.
                DwmFlush();
                if (cloaked)
                {
                    int uncloak = 0;
                    DwmSetWindowAttribute(hwnd, DwmCloakAttribute, ref uncloak, sizeof(int));
                }
                else
                {
                    window.Opacity = opacity;
                }
            };
            closed = (_, _) => Detach();
            window.ContentRendered += rendered;
            window.Closed += closed;
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmFlush();

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);
    }
}
