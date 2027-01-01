using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace LE1GalaxyMapEditor.Theming;

/// <summary>
/// Themed replacement for <see cref="MessageBox"/> inside LE1 Galaxy Map Editor.
/// When hosted in Legendary Explorer, delegates to LEX's <c>ThemedMessageBox</c> via <see cref="ShowHandler"/>;
/// otherwise renders a WPF dialog themed through <see cref="EditorThemeManager"/>.
/// </summary>
public static class EditorMessageBox
{
    /// <summary>
    /// Host-provided handler (wired by Legendary Explorer to <c>ThemedMessageBox.Show</c>).
    /// </summary>
    public static Func<Window?, string, string, MessageBoxButton, MessageBoxImage, MessageBoxResult, MessageBoxOptions, MessageBoxResult>? ShowHandler { get; set; }

    public static MessageBoxResult Show(string messageBoxText) =>
        Show(null, messageBoxText, string.Empty, MessageBoxButton.OK, MessageBoxImage.None, MessageBoxResult.None, MessageBoxOptions.None);

    public static MessageBoxResult Show(string messageBoxText, string caption) =>
        Show(null, messageBoxText, caption, MessageBoxButton.OK, MessageBoxImage.None, MessageBoxResult.None, MessageBoxOptions.None);

    public static MessageBoxResult Show(string messageBoxText, string caption, MessageBoxButton button) =>
        Show(null, messageBoxText, caption, button, MessageBoxImage.None, MessageBoxResult.None, MessageBoxOptions.None);

    public static MessageBoxResult Show(string messageBoxText, string caption, MessageBoxButton button, MessageBoxImage icon) =>
        Show(null, messageBoxText, caption, button, icon, MessageBoxResult.None, MessageBoxOptions.None);

    public static MessageBoxResult Show(string messageBoxText, string caption, MessageBoxButton button, MessageBoxImage icon, MessageBoxResult defaultResult) =>
        Show(null, messageBoxText, caption, button, icon, defaultResult, MessageBoxOptions.None);

    public static MessageBoxResult Show(string messageBoxText, string caption, MessageBoxButton button, MessageBoxImage icon, MessageBoxResult defaultResult, MessageBoxOptions options) =>
        Show(null, messageBoxText, caption, button, icon, defaultResult, options);

    public static MessageBoxResult Show(Window? owner, string messageBoxText) =>
        Show(owner, messageBoxText, string.Empty, MessageBoxButton.OK, MessageBoxImage.None, MessageBoxResult.None, MessageBoxOptions.None);

    public static MessageBoxResult Show(Window? owner, string messageBoxText, string caption) =>
        Show(owner, messageBoxText, caption, MessageBoxButton.OK, MessageBoxImage.None, MessageBoxResult.None, MessageBoxOptions.None);

    public static MessageBoxResult Show(Window? owner, string messageBoxText, string caption, MessageBoxButton button) =>
        Show(owner, messageBoxText, caption, button, MessageBoxImage.None, MessageBoxResult.None, MessageBoxOptions.None);

    public static MessageBoxResult Show(Window? owner, string messageBoxText, string caption, MessageBoxButton button, MessageBoxImage icon) =>
        Show(owner, messageBoxText, caption, button, icon, MessageBoxResult.None, MessageBoxOptions.None);

    public static MessageBoxResult Show(Window? owner, string messageBoxText, string caption, MessageBoxButton button, MessageBoxImage icon, MessageBoxResult defaultResult) =>
        Show(owner, messageBoxText, caption, button, icon, defaultResult, MessageBoxOptions.None);

    public static MessageBoxResult Show(
        Window? owner,
        string messageBoxText,
        string caption,
        MessageBoxButton button,
        MessageBoxImage icon,
        MessageBoxResult defaultResult,
        MessageBoxOptions options)
    {
        if (ShowHandler is { } handler)
        {
            return handler(owner, messageBoxText, caption, button, icon, defaultResult, options);
        }

        if (Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            return dispatcher.Invoke(() => Show(owner, messageBoxText, caption, button, icon, defaultResult, options));
        }

        owner ??= Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive);
        MessageBoxResult[] results = button switch
        {
            MessageBoxButton.OKCancel => [MessageBoxResult.OK, MessageBoxResult.Cancel],
            MessageBoxButton.YesNo => [MessageBoxResult.Yes, MessageBoxResult.No],
            MessageBoxButton.YesNoCancel => [MessageBoxResult.Yes, MessageBoxResult.No, MessageBoxResult.Cancel],
            _ => [MessageBoxResult.OK]
        };
        if (!results.Contains(defaultResult)) defaultResult = results[0];
        MessageBoxResult dismissResult = results.Contains(MessageBoxResult.Cancel) ? MessageBoxResult.Cancel
            : button is MessageBoxButton.YesNo ? MessageBoxResult.No : MessageBoxResult.OK;
        MessageBoxResult result = dismissResult;

        bool hasValidOwner = owner is { IsLoaded: true } && PresentationSource.FromVisual(owner) != null;
        var window = new Window
        {
            Title = caption ?? string.Empty,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = !hasValidOwner,
            WindowStartupLocation = hasValidOwner ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            MinWidth = 340,
            MaxWidth = 700,
            UseLayoutRounding = true,
            FlowDirection = options.HasFlag(MessageBoxOptions.RtlReading) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
        };
        if (hasValidOwner) window.Owner = owner;
        EditorThemeManager.Initialize(window);
        window.SetResourceReference(Control.BackgroundProperty, "SurfaceBrush");
        window.SetResourceReference(Control.ForegroundProperty, "PrimaryTextBrush");

        var text = new TextBlock
        {
            Text = messageBoxText ?? string.Empty,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = options.HasFlag(MessageBoxOptions.RightAlign) ? TextAlignment.Right : TextAlignment.Left,
            Margin = new Thickness(20, 20, 24, 20),
            MaxWidth = 600,
        };
        text.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryTextBrush");

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(12, 10, 12, 10)
        };
        foreach (MessageBoxResult option in results)
        {
            var optionButton = new Button
            {
                Content = option switch
                {
                    MessageBoxResult.OK => "OK",
                    MessageBoxResult.Cancel => "Cancel",
                    MessageBoxResult.Yes => "_Yes",
                    MessageBoxResult.No => "_No",
                    _ => option.ToString()
                },
                MinWidth = 88,
                Padding = new Thickness(10, 3, 10, 3),
                Margin = new Thickness(6, 0, 0, 0),
                IsDefault = option == defaultResult,
                IsCancel = option == dismissResult && results.Length > 1,
            };
            MessageBoxResult chosen = option;
            optionButton.Click += (_, _) =>
            {
                result = chosen;
                window.Close();
            };
            buttons.Children.Add(optionButton);
        }

        var buttonBar = new Border { Child = buttons, BorderThickness = new Thickness(0, 1, 0, 0) };
        buttonBar.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
        buttonBar.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        DockPanel.SetDock(buttonBar, Dock.Bottom);

        var root = new DockPanel();
        root.Children.Add(buttonBar);
        root.Children.Add(text);
        window.Content = root;

        window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                result = dismissResult;
                window.Close();
                e.Handled = true;
            }
            else if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control)
            {
                try { Clipboard.SetText($"{caption}\n\n{messageBoxText}"); } catch { /* clipboard busy */ }
                e.Handled = true;
            }
        };
        window.Loaded += (_, _) =>
        {
            if (buttons.Children.OfType<Button>().FirstOrDefault(b => b.IsDefault) is { } defaultButton) defaultButton.Focus();
        };

        window.ShowDialog();
        return result;
    }
}
