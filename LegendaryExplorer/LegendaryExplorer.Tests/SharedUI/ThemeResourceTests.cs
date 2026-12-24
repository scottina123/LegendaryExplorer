using System;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using LegendaryExplorer.Misc;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.SharedUI;

[TestClass]
public class ThemeResourceTests
{
    [STATestMethod]
    public void DarkThemesResolveTheirOwnSemanticPalettes()
    {
        typeof(Application).GetField("_resourceAssembly", BindingFlags.Static | BindingFlags.NonPublic)!
            .SetValue(null, typeof(App).Assembly);

        ResourceDictionary traditional = LoadTheme("DarkTheme.xaml");
        ResourceDictionary modern = LoadTheme("ModernDarkTheme.xaml");

        Assert.AreEqual(Color.FromRgb(0x1E, 0x1E, 0x1E), traditional["AppBackgroundColor"]);
        Assert.AreEqual(Color.FromRgb(0x0A, 0x10, 0x18), modern["AppBackgroundColor"]);
        Assert.AreEqual(Color.FromRgb(0x1E, 0x1E, 0x1E), traditional["CanvasBackgroundColor"]);
        Assert.AreEqual(Color.FromRgb(0x05, 0x08, 0x0D), modern["CanvasBackgroundColor"]);

        Assert.AreEqual(Color.FromArgb(0x44, 0xFF, 0xFE, 0xC4),
            ((SolidColorBrush)traditional["PropertyObjectSurfaceBrush"]).Color);
        Assert.AreEqual(Color.FromRgb(0x4C, 0x51, 0x0B),
            ((SolidColorBrush)modern["PropertyObjectSurfaceBrush"]).Color);
        Assert.AreEqual(Color.FromRgb(0x30, 0x32, 0x34),
            ((SolidColorBrush)traditional["ToolBoxAccentBrush"]).Color);
        Assert.AreEqual(Color.FromRgb(0x24, 0x3E, 0x4B),
            ((SolidColorBrush)modern["ToolBoxAccentBrush"]).Color);
    }

    [STATestMethod]
    public void CodePaletteMatchesXamlTokens()
    {
        typeof(Application).GetField("_resourceAssembly", BindingFlags.Static | BindingFlags.NonPublic)!
            .SetValue(null, typeof(App).Assembly);

        foreach ((string file, DarkThemePalette palette) in new[]
                 {
                     ("DarkTheme.xaml", DarkThemePalette.Dark),
                     ("ModernDarkTheme.xaml", DarkThemePalette.ModernDark)
                 })
        {
            ResourceDictionary theme = LoadTheme(file);
            Assert.AreEqual(theme["AppBackgroundColor"], DarkThemePalette.ToMedia(palette.AppBackground), file);
            Assert.AreEqual(theme["CanvasBackgroundColor"], DarkThemePalette.ToMedia(palette.Canvas), file);
            Assert.AreEqual(theme["TextColor"], DarkThemePalette.ToMedia(palette.Text), file);
            Assert.AreEqual(theme["MutedTextColor"], DarkThemePalette.ToMedia(palette.MutedText), file);
            Assert.AreEqual(theme["PanelColor"], DarkThemePalette.ToMedia(palette.Panel), file);
            Assert.AreEqual(theme["StructuralBorderColor"], DarkThemePalette.ToMedia(palette.StructuralBorder), file);
            Assert.AreEqual(theme["AccentColor"], DarkThemePalette.ToMedia(palette.Accent), file);
            Assert.AreEqual(theme["SelectedBackgroundColor"], DarkThemePalette.ToMedia(palette.Selection), file);
            Assert.AreEqual(theme["SelectedBackgroundColor"],
                ((SolidColorBrush)theme["TlkSelectedRowBrush"]).Color,
                $"{file} TlkSelectedRowBrush must match the theme's SelectedBackgroundColor.");
        }
    }

    [STATestMethod]
    public void DarkTreeViewItemsKeepVirtualization()
    {
        typeof(Application).GetField("_resourceAssembly", BindingFlags.Static | BindingFlags.NonPublic)!
            .SetValue(null, typeof(App).Assembly);

        foreach (string file in new[] { "DarkTheme.xaml", "ModernDarkTheme.xaml" })
        {
            var style = (Style)LoadTheme(file)[typeof(System.Windows.Controls.TreeViewItem)];
            bool virtualizes = false;
            foreach (TriggerBase trigger in style.Triggers)
            {
                if (trigger is Trigger { Property: var property, Value: true } t
                    && property == System.Windows.Controls.VirtualizingPanel.IsVirtualizingProperty)
                {
                    foreach (SetterBase setter in t.Setters)
                        virtualizes |= setter is Setter { Property: var p } && p == System.Windows.Controls.ItemsControl.ItemsPanelProperty;
                }
            }
            Assert.IsTrue(virtualizes, $"{file} TreeViewItem style must switch to a VirtualizingStackPanel when virtualizing.");
        }
    }

    [TestMethod]
    public void ThemeNamesAreValidatedAndClassified()
    {
        Assert.AreEqual(AppTheme.Light, ThemeManager.ParseThemeName(null));
        Assert.AreEqual(AppTheme.Light, ThemeManager.ParseThemeName("unsupported"));
        Assert.AreEqual(AppTheme.Light, ThemeManager.ParseThemeName("99"));
        Assert.AreEqual(AppTheme.Dark, ThemeManager.ParseThemeName("dark"));
        Assert.AreEqual(AppTheme.ModernDark, ThemeManager.ParseThemeName("ModernDark"));
        Assert.IsTrue(ThemeManager.IsDarkThemeName("Dark"));
        Assert.IsTrue(ThemeManager.IsDarkThemeName("ModernDark"));
        Assert.IsFalse(ThemeManager.IsDarkThemeName("Light"));
    }

    [STATestMethod]
    public void LevelEditorButtonBaseDefinesThemedTemplate()
    {
        typeof(Application).GetField("_resourceAssembly", BindingFlags.Static | BindingFlags.NonPublic)!
            .SetValue(null, typeof(App).Assembly);

        ResourceDictionary styles = (ResourceDictionary)Application.LoadComponent(
            new Uri("/LegendaryExplorer;component/Tools/LevelEditor/LevelEditorStyles.xaml", UriKind.Relative));

        var style = (Style)styles["EditorButtonBase"];
        Assert.AreEqual(typeof(System.Windows.Controls.Primitives.ButtonBase), style.TargetType);

        bool hasTemplate = false;
        bool hasTransparentBackground = false;
        foreach (SetterBase setterBase in style.Setters)
        {
            if (setterBase is Setter setter)
            {
                if (setter.Property == System.Windows.Controls.Control.TemplateProperty && setter.Value is System.Windows.Controls.ControlTemplate)
                    hasTemplate = true;
                if (setter.Property == System.Windows.Controls.Control.BackgroundProperty
                    && setter.Value is SolidColorBrush brush
                    && brush.Color == Colors.Transparent)
                    hasTransparentBackground = true;
            }
        }

        Assert.IsTrue(hasTemplate, "EditorButtonBase must define a themed ControlTemplate so Buttons using it do not fall back to the light Aero2 default.");
        Assert.IsTrue(hasTransparentBackground, "EditorButtonBase should use a transparent resting background so list-row buttons follow the panel theme.");
    }

    [STATestMethod]
    public void ScrollBarArrowsScrollToEndsInAllThemes()
    {
        typeof(Application).GetField("_resourceAssembly", BindingFlags.Static | BindingFlags.NonPublic)!
            .SetValue(null, typeof(App).Assembly);

        foreach (string file in new[] { "LightTheme.xaml", "DarkTheme.xaml", "ModernDarkTheme.xaml" })
        {
            ResourceDictionary theme = LoadTheme(file);

            var verticalTemplate = (System.Windows.Controls.ControlTemplate)theme["VerticalScrollBar"];
            var verticalScrollBar = new System.Windows.Controls.Primitives.ScrollBar
            {
                Orientation = System.Windows.Controls.Orientation.Vertical,
                Template = verticalTemplate,
                Resources = theme
            };
            verticalScrollBar.ApplyTemplate();

            var verticalButtons = FindVisualChildren<System.Windows.Controls.Primitives.RepeatButton>(verticalScrollBar);
            Assert.IsTrue(verticalButtons.Exists(b => b.Command == System.Windows.Controls.Primitives.ScrollBar.ScrollToTopCommand),
                $"{file} VerticalScrollBar must use ScrollToTopCommand so clicking the top arrow jumps to the top.");
            Assert.IsTrue(verticalButtons.Exists(b => b.Command == System.Windows.Controls.Primitives.ScrollBar.ScrollToBottomCommand),
                $"{file} VerticalScrollBar must use ScrollToBottomCommand so clicking the bottom arrow jumps to the bottom.");
            Assert.IsFalse(verticalButtons.Exists(b => b.Command == System.Windows.Controls.Primitives.ScrollBar.LineUpCommand
                                                       || b.Command == System.Windows.Controls.Primitives.ScrollBar.LineDownCommand),
                $"{file} VerticalScrollBar must not bind arrow buttons to LineUp/LineDown.");

            var horizontalTemplate = (System.Windows.Controls.ControlTemplate)theme["HorizontalScrollBar"];
            var horizontalScrollBar = new System.Windows.Controls.Primitives.ScrollBar
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                Template = horizontalTemplate,
                Resources = theme
            };
            horizontalScrollBar.ApplyTemplate();

            var horizontalButtons = FindVisualChildren<System.Windows.Controls.Primitives.RepeatButton>(horizontalScrollBar);
            Assert.IsTrue(horizontalButtons.Exists(b => b.Command == System.Windows.Controls.Primitives.ScrollBar.ScrollToLeftEndCommand),
                $"{file} HorizontalScrollBar must use ScrollToLeftEndCommand so clicking the left arrow jumps to the left end.");
            Assert.IsTrue(horizontalButtons.Exists(b => b.Command == System.Windows.Controls.Primitives.ScrollBar.ScrollToRightEndCommand),
                $"{file} HorizontalScrollBar must use ScrollToRightEndCommand so clicking the right arrow jumps to the right end.");
            Assert.IsFalse(horizontalButtons.Exists(b => b.Command == System.Windows.Controls.Primitives.ScrollBar.LineLeftCommand
                                                         || b.Command == System.Windows.Controls.Primitives.ScrollBar.LineRightCommand),
                $"{file} HorizontalScrollBar must not bind arrow buttons to LineLeft/LineRight.");
        }
    }

    [STATestMethod]
    public void DarkThemeTextBoxAndToolBarStylesAreNotShadowedByAppResources()
    {
        typeof(Application).GetField("_resourceAssembly", BindingFlags.Static | BindingFlags.NonPublic)!
            .SetValue(null, typeof(App).Assembly);

        ResourceDictionary appResources = LoadTheme("AppResources.xaml");
        var directKeys = new System.Collections.Generic.HashSet<object>();
        foreach (object key in appResources.Keys) directKeys.Add(key);
        Assert.IsFalse(directKeys.Contains(typeof(System.Windows.Controls.TextBox)),
            "AppResources.xaml must not directly define TextBox style or it shadows DarkTheme.xaml.");
        Assert.IsFalse(directKeys.Contains(typeof(System.Windows.Controls.ToolBar)),
            "AppResources.xaml must not directly define ToolBar style or it shadows DarkTheme.xaml.");
        Assert.IsFalse(directKeys.Contains(typeof(System.Windows.Controls.ToolBarTray)),
            "AppResources.xaml must not directly define ToolBarTray style or it shadows DarkTheme.xaml.");
        Assert.IsFalse(directKeys.Contains(typeof(System.Windows.Controls.Primitives.ToggleButton)),
            "AppResources.xaml must not directly define ToggleButton style or it shadows DarkTheme.xaml.");
        Assert.IsFalse(directKeys.Contains(System.Windows.Controls.ToolBar.ToggleButtonStyleKey),
            "AppResources.xaml must not directly define ToolBar.ToggleButtonStyleKey or it shadows DarkTheme.xaml.");

        ResourceDictionary dark = LoadTheme("DarkTheme.xaml");
        appResources.MergedDictionaries.Add(dark);
        appResources.MergedDictionaries.RemoveAt(0);
        Assert.AreSame(dark[typeof(System.Windows.Controls.TextBox)], appResources[typeof(System.Windows.Controls.TextBox)],
            "Active dark theme TextBox style must resolve through AppResources without being shadowed.");
        var textBoxStyle = (Style)dark[typeof(System.Windows.Controls.TextBox)];
        var textBox = new System.Windows.Controls.TextBox
        {
            Style = textBoxStyle,
            Resources = dark
        };
        System.Windows.Controls.ScrollViewer.SetVerticalScrollBarVisibility(textBox, System.Windows.Controls.ScrollBarVisibility.Auto);
        System.Windows.Controls.ScrollViewer.SetHorizontalScrollBarVisibility(textBox, System.Windows.Controls.ScrollBarVisibility.Visible);
        textBox.ApplyTemplate();

        var host = (System.Windows.Controls.ScrollViewer)textBox.Template.FindName("PART_ContentHost", textBox);
        Assert.IsNotNull(host);
        Assert.AreEqual(System.Windows.Controls.ScrollBarVisibility.Auto, host.VerticalScrollBarVisibility,
            "DarkTheme TextBox PART_ContentHost must respect ScrollViewer.VerticalScrollBarVisibility.");
        Assert.AreEqual(System.Windows.Controls.ScrollBarVisibility.Visible, host.HorizontalScrollBarVisibility,
            "DarkTheme TextBox PART_ContentHost must respect ScrollViewer.HorizontalScrollBarVisibility.");
        Assert.IsTrue(LegendaryExplorer.SharedUI.TextBoxBehavior.GetTripleClickSelectAll(textBox),
            "DarkTheme TextBox style must preserve TripleClickSelectAll.");
    }

    [STATestMethod]
    public void FreezeResourcesFreezesThemeBrushes()
    {
        typeof(Application).GetField("_resourceAssembly", BindingFlags.Static | BindingFlags.NonPublic)!
            .SetValue(null, typeof(App).Assembly);

        foreach (string file in new[] { "LightTheme.xaml", "DarkTheme.xaml", "ModernDarkTheme.xaml" })
        {
            ResourceDictionary theme = LoadTheme(file);
            ThemeManager.FreezeResources(theme);
            Assert.IsTrue(((SolidColorBrush)theme["ExportIndexBrush"]).IsFrozen,
                $"{file} ExportIndexBrush should be frozen.");
            if (theme.Contains("AppBackgroundBrush"))
            {
                Assert.IsTrue(((SolidColorBrush)theme["AppBackgroundBrush"]).IsFrozen,
                    $"{file} AppBackgroundBrush should be frozen.");
            }
        }
    }

    [STATestMethod]
    public void GalaxyMapDarkTitleBarCleansUpHandleOnClose()
    {
        var window = new Window
        {
            Width = 200,
            Height = 150,
            Left = -10000,
            Top = -10000,
            Opacity = 0,
            ShowActivated = false,
            ShowInTaskbar = false
        };
        var bgField = typeof(LE1GalaxyMapEditor.Infrastructure.DarkTitleBar).GetField("BackgroundColors",
            BindingFlags.Static | BindingFlags.NonPublic)!;
        var bgDict = (System.Collections.Generic.Dictionary<IntPtr, int>)bgField.GetValue(null)!;
        IntPtr hwnd = IntPtr.Zero;
        try
        {
            LE1GalaxyMapEditor.Infrastructure.DarkTitleBar.Apply(window, LE1GalaxyMapEditor.Theming.EditorTheme.ModernDark);
            LE1GalaxyMapEditor.Infrastructure.DarkTitleBar.Apply(window, LE1GalaxyMapEditor.Theming.EditorTheme.Dark);
            window.Show();
            hwnd = new System.Windows.Interop.WindowInteropHelper(window).Handle;
            Assert.AreNotEqual(IntPtr.Zero, hwnd);
            Assert.IsTrue(bgDict.ContainsKey(hwnd), "DarkTitleBar must track the active window handle.");
        }
        finally
        {
            window.Close();
        }

        Assert.IsFalse(bgDict.ContainsKey(hwnd),
            "DarkTitleBar must remove the window handle from BackgroundColors when the window closes.");
    }

    private static System.Collections.Generic.List<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        var results = new System.Collections.Generic.List<T>();
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) results.Add(match);
            results.AddRange(FindVisualChildren<T>(child));
        }
        return results;
    }

    private static ResourceDictionary LoadTheme(string fileName) =>
        (ResourceDictionary)Application.LoadComponent(
            new Uri($"/LegendaryExplorer;component/{fileName}", UriKind.Relative));
}
