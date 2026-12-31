using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media.Imaging;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.DialogueEditor;
using LegendaryExplorer.Tools.SequenceObjects;
using LegendaryExplorer.Tools.WwiseEditor;
using Color = System.Drawing.Color;

namespace LegendaryExplorer.Misc
{
    public enum AppTheme
    {
        Light,
        Dark,
        ModernDark
    }

    /// <summary>
    /// Manages application theme switching without coupling custom renderers to WPF resources.
    /// </summary>
    public static class ThemeManager
    {
        private const string DarkThemeUri = "/LegendaryExplorer;component/DarkTheme.xaml";
        private const string ModernDarkThemeUri = "/LegendaryExplorer;component/ModernDarkTheme.xaml";
        private const string LightThemeUri = "/LegendaryExplorer;component/LightTheme.xaml";
        private static readonly Dictionary<AppTheme, ResourceDictionary> ThemeDictionaries = new();
        private static readonly HashSet<ResourceDictionary> SeenThemeDictionaries = new(ReferenceEqualityComparer.Instance);
        private static bool _isApplyingTheme;
        private static AppTheme? _lastAppliedTheme;
        private static ResourceDictionary _lastAppliedResources;

        /// <summary>
        /// Event that fires when the theme changes. Subscribe to this to update custom themed controls.
        /// </summary>
        public static event EventHandler<bool> ThemeChanged;

        public static AppTheme CurrentTheme => ParseThemeName(Settings.Global_Theme);
        public static bool IsDarkTheme => CurrentTheme != AppTheme.Light;
        public static bool IsModernDark => CurrentTheme == AppTheme.ModernDark;
        public static Color DarkCanvasDrawingColor => (DarkThemePalette.Current ?? DarkThemePalette.Dark).Canvas;
        public static System.Windows.Media.Color DarkCanvasMediaColor => DarkThemePalette.ToMedia(DarkCanvasDrawingColor);
        public static System.Windows.Media.Color MeshplorerBackgroundMediaColor => DarkThemePalette.Current is { } palette
            ? DarkThemePalette.ToMedia(palette.MeshplorerBackground)
            : System.Windows.Media.Color.FromRgb(128, 128, 128);
        public static Color PathfindingBackgroundDrawingColor => DarkThemePalette.Current?.PathfindingBackground
            ?? Color.FromArgb(130, 130, 130);
        public static bool IsDarkCanvasColor(System.Windows.Media.Color color) => DarkThemePalette.IsDarkCanvasColor(color);

        public static bool IsDarkThemeName(string themeName) => ParseThemeName(themeName) != AppTheme.Light;

        public static AppTheme ParseThemeName(string themeName) =>
            Enum.TryParse(themeName, true, out AppTheme theme) && Enum.IsDefined(theme)
                ? theme
                : AppTheme.Light;

        /// <summary>
        /// Applies the current theme based on settings.
        /// </summary>
        public static void ApplyTheme()
        {
            ApplyTheme(CurrentTheme);
        }

        /// <summary>
        /// Applies the specified theme.
        /// </summary>
        /// <param name="isDarkMode">True for dark mode, false for light mode.</param>
        public static void ApplyTheme(bool isDarkMode)
        {
            ApplyTheme(isDarkMode ? AppTheme.Dark : AppTheme.Light);
        }

        /// <summary>
        /// Applies the specified application theme.
        /// </summary>
        public static void ApplyTheme(AppTheme theme)
        {
            if (Application.Current == null || _isApplyingTheme)
                return;

            _isApplyingTheme = true;
            try
            {
                ResourceDictionary appResources = Application.Current.Resources;
                var mergedDictionaries = appResources.MergedDictionaries;
                string targetThemeUri = GetThemeUri(theme);
                string targetThemeFile = GetThemeFileName(targetThemeUri);
                ResourceDictionary targetDictionary = mergedDictionaries.FirstOrDefault(rd =>
                    IsThemeDictionary(rd, targetThemeFile));

                bool changedDictionaries = false;
                if (targetDictionary == null)
                {
                    if (!ThemeDictionaries.TryGetValue(theme, out targetDictionary))
                    {
                        targetDictionary = new ResourceDictionary
                        {
                            Source = new Uri(targetThemeUri, UriKind.Relative)
                        };
                        FreezeResources(targetDictionary);
                        ThemeDictionaries[theme] = targetDictionary;
                    }

                    // Add before removing the previous theme. An intermediate resource gap
                    // can make live WPF controls re-template against incomplete resources.
                    mergedDictionaries.Add(targetDictionary);
                    changedDictionaries = true;
                }
                else
                {
                    FreezeResources(targetDictionary);
                }

                SeenThemeDictionaries.Add(targetDictionary);

                foreach (ResourceDictionary oldTheme in mergedDictionaries
                             .Where(rd => rd != targetDictionary && IsThemeDictionary(rd))
                             .ToList())
                {
                    SeenThemeDictionaries.Add(oldTheme);
                    mergedDictionaries.Remove(oldTheme);
                    changedDictionaries = true;
                }

                bool sameResources = ReferenceEquals(_lastAppliedResources, appResources);
                if (!changedDictionaries && sameResources && _lastAppliedTheme == theme)
                {
                    return;
                }

                _lastAppliedTheme = theme;
                _lastAppliedResources = appResources;

                ApplyGraphEditorTheme(theme);
                ThemeChanged?.Invoke(null, theme != AppTheme.Light);
            }
            finally
            {
                _isApplyingTheme = false;
            }
        }

        /// <summary>
        /// Freezes immutable Freezable resources (brushes, geometries, transforms) inside a dictionary
        /// and its merged dictionaries so live WPF controls do not attach thousands of Changed listeners.
        /// </summary>
        internal static void FreezeResources(ResourceDictionary dictionary)
        {
            if (dictionary == null) return;
            FreezeResourcesCore(dictionary, new HashSet<ResourceDictionary>(ReferenceEqualityComparer.Instance));
        }

        private static void FreezeResourcesCore(ResourceDictionary dictionary, HashSet<ResourceDictionary> visited)
        {
            if (!visited.Add(dictionary)) return;

            foreach (ResourceDictionary merged in dictionary.MergedDictionaries)
            {
                FreezeResourcesCore(merged, visited);
            }

            foreach (object key in dictionary.Keys)
            {
                if (dictionary[key] is Freezable { CanFreeze: true, IsFrozen: false } freezable
                    and not BitmapSource)
                {
                    freezable.Freeze();
                }
            }
        }

        internal static bool IsThemeStyle(object resourceKey, Style style)
        {
            if (resourceKey == null || style == null) return false;

            foreach (ResourceDictionary dictionary in SeenThemeDictionaries)
            {
                if (ReferenceEquals(dictionary[resourceKey], style))
                {
                    return true;
                }
            }

            if (Application.Current?.Resources is { } appResources)
            {
                foreach (ResourceDictionary dictionary in appResources.MergedDictionaries)
                {
                    if (IsThemeDictionary(dictionary) && ReferenceEquals(dictionary[resourceKey], style))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static string GetThemeUri(AppTheme theme) => theme switch
        {
            AppTheme.Dark => DarkThemeUri,
            AppTheme.ModernDark => ModernDarkThemeUri,
            _ => LightThemeUri
        };

        private static string GetThemeFileName(string uri) => uri[(uri.LastIndexOf('/') + 1)..];

        private static bool IsThemeDictionary(ResourceDictionary dictionary, string fileName = null)
        {
            string source = dictionary.Source?.OriginalString;
            if (string.IsNullOrEmpty(source)) return false;

            string sourceFile = GetThemeFileName(source);
            return fileName != null
                ? string.Equals(sourceFile, fileName, StringComparison.OrdinalIgnoreCase)
                : string.Equals(sourceFile, "LightTheme.xaml", StringComparison.OrdinalIgnoreCase)
                  || string.Equals(sourceFile, "DarkTheme.xaml", StringComparison.OrdinalIgnoreCase)
                  || string.Equals(sourceFile, "ModernDarkTheme.xaml", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Applies theme colors to the static graph editor properties used by SObj and other graph objects.
        /// This ensures correct colors even when graph editors aren't open.
        /// </summary>
        /// <param name="theme">The active application theme.</param>
        private static void ApplyGraphEditorTheme(AppTheme theme)
        {
            if (DarkThemePalette.For(theme) is { } palette)
            {
                SObj.NodeBrushColor = palette.GraphNode;
                SObj.TitleBoxBrushColor = palette.GraphTitleBox;
                SObj.CommentTextColor = palette.GraphComment;
                SObj.BoxTextColor = palette.GraphText;

                DBox.lineColor = DarkThemePalette.DialogueLine;
                DObj.linkTextColor = DarkThemePalette.DialogueLinkText;
                DObj.paraintColor = DarkThemePalette.DialogueParaint;
                DObj.renintColor = DarkThemePalette.DialogueRenint;
                DObj.agreeColor = DarkThemePalette.DialogueAgree;
                DObj.disagreeColor = DarkThemePalette.DialogueDisagree;
                DObj.friendlyColor = DarkThemePalette.DialogueFriendly;
                DObj.hostileColor = DarkThemePalette.DialogueHostile;
                DObj.connectionColor = palette.GraphConnection;
                DObj.entryColor = DarkThemePalette.DialogueEntry;
                DObj.entryPenColor = DarkThemePalette.DialogueEntryPen;
                DObj.replyColor = DarkThemePalette.DialogueReply;
                DObj.replyPenColor = DarkThemePalette.DialogueReplyPen;
                DObj.graphBackgroundColor = palette.Canvas;
                DObj.boxColor = palette.GraphNode;
                DObj.boxTextColor = palette.GraphText;
            }
            else
            {
                // Light theme defaults
                SObj.NodeBrushColor = Color.FromArgb(140, 140, 140);
                SObj.TitleBoxBrushColor = Color.FromArgb(112, 112, 112);
                SObj.CommentTextColor = Color.FromArgb(25, 25, 112);
                SObj.BoxTextColor = Color.FromArgb(255, 255, 255);

                // Dialogue Editor light theme
                DBox.lineColor = Color.White;
                DObj.linkTextColor = Color.Black;
                DObj.paraintColor = Color.Blue;
                DObj.renintColor = Color.Red;
                DObj.agreeColor = Color.DodgerBlue;
                DObj.disagreeColor = Color.Tomato;
                DObj.friendlyColor = Color.FromArgb(3, 3, 116);
                DObj.hostileColor = Color.FromArgb(116, 3, 3);
                DObj.connectionColor = Color.Black;
                DObj.entryColor = Color.FromArgb(218, 165, 32);
                DObj.entryPenColor = Color.Black;
                DObj.replyColor = Color.FromArgb(64, 224, 208);
                DObj.replyPenColor = Color.Black;
                DObj.graphBackgroundColor = Color.FromArgb(115, 115, 115);
                DObj.boxColor = Color.FromArgb(80, 80, 80);
                DObj.boxTextColor = Color.White;
            }
        }
    }
}
