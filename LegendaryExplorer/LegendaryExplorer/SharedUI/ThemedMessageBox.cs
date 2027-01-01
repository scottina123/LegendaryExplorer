using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WinFormsDialogResult = System.Windows.Forms.DialogResult;
using WinFormsIWin32Window = System.Windows.Forms.IWin32Window;
using WinFormsMessageBoxButtons = System.Windows.Forms.MessageBoxButtons;
using WinFormsMessageBoxDefaultButton = System.Windows.Forms.MessageBoxDefaultButton;
using WinFormsMessageBoxIcon = System.Windows.Forms.MessageBoxIcon;
using WinFormsMessageBoxOptions = System.Windows.Forms.MessageBoxOptions;

namespace LegendaryExplorer.SharedUI
{
    /// <summary>
    /// A drop-in for <see cref="MessageBox"/> (same overloads and results) drawn as a WPF window, so it follows the app theme (Light / Dark /
    /// Modern Dark): the native message box ignores WPF themes.
    /// <para>
    /// All calls to <see cref="System.Windows.MessageBox.Show"/> and <see cref="System.Windows.Forms.MessageBox.Show"/> across the project
    /// are automatically intercepted at compile time by <c>LegendaryExplorer.SourceGenerators.MessageBoxInterceptorGenerator</c> and routed here.
    /// </para>
    /// </summary>
    public static class ThemedMessageBox
    {
        private static readonly Dictionary<MessageBoxImage, ImageSource> IconCache = new();

        internal readonly record struct DialogButtonSpec<TResult>(TResult Result, string Label);

        /// <summary>
        /// Optional test hook allowing automated tests to intercept calls without opening a modal dialog.
        /// </summary>
        internal static Func<Window, string, string, MessageBoxButton, MessageBoxImage, MessageBoxResult, MessageBoxOptions, MessageBoxResult?> TestShowHook { get; set; }

        /// <summary>
        /// Optional test hook allowing automated tests to intercept WinForms calls without opening a modal dialog.
        /// </summary>
        internal static Func<WinFormsIWin32Window, string, string, WinFormsMessageBoxButtons, WinFormsMessageBoxIcon, WinFormsMessageBoxDefaultButton, WinFormsMessageBoxOptions, WinFormsDialogResult?> TestShowWinFormsHook { get; set; }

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
        public static MessageBoxResult Show(Window owner, string messageBoxText) =>
            Show(owner, messageBoxText, string.Empty, MessageBoxButton.OK, MessageBoxImage.None, MessageBoxResult.None, MessageBoxOptions.None);
        public static MessageBoxResult Show(Window owner, string messageBoxText, string caption) =>
            Show(owner, messageBoxText, caption, MessageBoxButton.OK, MessageBoxImage.None, MessageBoxResult.None, MessageBoxOptions.None);
        public static MessageBoxResult Show(Window owner, string messageBoxText, string caption, MessageBoxButton button) =>
            Show(owner, messageBoxText, caption, button, MessageBoxImage.None, MessageBoxResult.None, MessageBoxOptions.None);
        public static MessageBoxResult Show(Window owner, string messageBoxText, string caption, MessageBoxButton button, MessageBoxImage icon) =>
            Show(owner, messageBoxText, caption, button, icon, MessageBoxResult.None, MessageBoxOptions.None);
        public static MessageBoxResult Show(Window owner, string messageBoxText, string caption, MessageBoxButton button, MessageBoxImage icon,
            MessageBoxResult defaultResult) =>
            Show(owner, messageBoxText, caption, button, icon, defaultResult, MessageBoxOptions.None);

        public static MessageBoxResult Show(Window owner, string messageBoxText, string caption, MessageBoxButton button, MessageBoxImage icon,
            MessageBoxResult defaultResult, MessageBoxOptions options)
        {
            if (TestShowHook is { } hook && hook(owner, messageBoxText, caption, button, icon, defaultResult, options) is { } hookedResult)
            {
                return hookedResult;
            }

            if (Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
            {
                return dispatcher.Invoke(() => Show(owner, messageBoxText, caption, button, icon, defaultResult, options));
            }

            // Very early or non-STA headless fallback where a WPF Window cannot be created.
            if (Application.Current == null && Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
            {
                return MessageBox.Show(messageBoxText ?? string.Empty, caption ?? string.Empty, button, icon, defaultResult, options);
            }

            DialogButtonSpec<MessageBoxResult>[] specs = button switch
            {
                MessageBoxButton.OKCancel => [new(MessageBoxResult.OK, "OK"), new(MessageBoxResult.Cancel, "Cancel")],
                MessageBoxButton.YesNo => [new(MessageBoxResult.Yes, "_Yes"), new(MessageBoxResult.No, "_No")],
                MessageBoxButton.YesNoCancel => [new(MessageBoxResult.Yes, "_Yes"), new(MessageBoxResult.No, "_No"), new(MessageBoxResult.Cancel, "Cancel")],
                _ => [new(MessageBoxResult.OK, "OK")]
            };

            if (!specs.Any(s => s.Result == defaultResult)) defaultResult = specs[0].Result;

            // What closing the window (X or Esc) means, as the native box: Cancel where there is one, otherwise OK; a Yes/No box answers No.
            MessageBoxResult dismissResult = specs.Any(s => s.Result == MessageBoxResult.Cancel) ? MessageBoxResult.Cancel
                : button is MessageBoxButton.YesNo ? MessageBoxResult.No : MessageBoxResult.OK;

            return ShowCore(
                owner,
                messageBoxText,
                caption,
                icon,
                specs,
                defaultResult,
                dismissResult,
                rightToLeft: options.HasFlag(MessageBoxOptions.RtlReading),
                rightAlign: options.HasFlag(MessageBoxOptions.RightAlign));
        }

        public static WinFormsDialogResult ShowWinForms(
            WinFormsIWin32Window owner,
            string text,
            string caption = "",
            WinFormsMessageBoxButtons buttons = WinFormsMessageBoxButtons.OK,
            WinFormsMessageBoxIcon icon = WinFormsMessageBoxIcon.None,
            WinFormsMessageBoxDefaultButton defaultButton = WinFormsMessageBoxDefaultButton.Button1,
            WinFormsMessageBoxOptions options = 0)
        {
            if (TestShowWinFormsHook is { } hook && hook(owner, text, caption, buttons, icon, defaultButton, options) is { } hookedResult)
            {
                return hookedResult;
            }

            if (Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
            {
                return dispatcher.Invoke(() => ShowWinForms(owner, text, caption, buttons, icon, defaultButton, options));
            }

            if (Application.Current == null && Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
            {
                return System.Windows.Forms.MessageBox.Show(owner, text ?? string.Empty, caption ?? string.Empty, buttons, icon, defaultButton, options);
            }

            Window wpfOwner = ResolveWpfOwner(owner);
            DialogButtonSpec<WinFormsDialogResult>[] specs = buttons switch
            {
                WinFormsMessageBoxButtons.OKCancel => [new(WinFormsDialogResult.OK, "OK"), new(WinFormsDialogResult.Cancel, "Cancel")],
                WinFormsMessageBoxButtons.YesNo => [new(WinFormsDialogResult.Yes, "_Yes"), new(WinFormsDialogResult.No, "_No")],
                WinFormsMessageBoxButtons.YesNoCancel => [new(WinFormsDialogResult.Yes, "_Yes"), new(WinFormsDialogResult.No, "_No"), new(WinFormsDialogResult.Cancel, "Cancel")],
                WinFormsMessageBoxButtons.RetryCancel => [new(WinFormsDialogResult.Retry, "_Retry"), new(WinFormsDialogResult.Cancel, "Cancel")],
                WinFormsMessageBoxButtons.AbortRetryIgnore => [new(WinFormsDialogResult.Abort, "_Abort"), new(WinFormsDialogResult.Retry, "_Retry"), new(WinFormsDialogResult.Ignore, "_Ignore")],
                WinFormsMessageBoxButtons.CancelTryContinue => [new(WinFormsDialogResult.Cancel, "Cancel"), new(WinFormsDialogResult.TryAgain, "_Try Again"), new(WinFormsDialogResult.Continue, "_Continue")],
                _ => [new(WinFormsDialogResult.OK, "OK")]
            };

            int defaultIndex = defaultButton switch
            {
                WinFormsMessageBoxDefaultButton.Button2 => 1,
                WinFormsMessageBoxDefaultButton.Button3 => 2,
                _ => 0
            };
            if (defaultIndex >= specs.Length) defaultIndex = 0;
            WinFormsDialogResult defaultResult = specs[defaultIndex].Result;

            WinFormsDialogResult dismissResult = specs.Any(s => s.Result == WinFormsDialogResult.Cancel) ? WinFormsDialogResult.Cancel
                : buttons is WinFormsMessageBoxButtons.YesNo ? WinFormsDialogResult.No
                : specs[0].Result;

            return ShowCore(
                wpfOwner,
                text,
                caption,
                MapWinFormsIcon(icon),
                specs,
                defaultResult,
                dismissResult,
                rightToLeft: options.HasFlag(WinFormsMessageBoxOptions.RtlReading),
                rightAlign: options.HasFlag(WinFormsMessageBoxOptions.RightAlign));
        }

        private static Window ResolveWpfOwner(WinFormsIWin32Window owner)
        {
            if (owner == null || owner.Handle == IntPtr.Zero || Application.Current == null)
            {
                return null;
            }

            foreach (Window candidate in Application.Current.Windows.OfType<Window>())
            {
                if (new WindowInteropHelper(candidate).Handle == owner.Handle)
                {
                    return candidate;
                }
            }

            return null;
        }

        private static MessageBoxImage MapWinFormsIcon(WinFormsMessageBoxIcon icon) => (int)icon switch
        {
            16 => MessageBoxImage.Error,
            32 => MessageBoxImage.Question,
            48 => MessageBoxImage.Warning,
            64 => MessageBoxImage.Information,
            _ => MessageBoxImage.None
        };

        private static TResult ShowCore<TResult>(
            Window owner,
            string messageBoxText,
            string caption,
            MessageBoxImage icon,
            DialogButtonSpec<TResult>[] specs,
            TResult defaultResult,
            TResult dismissResult,
            bool rightToLeft,
            bool rightAlign) where TResult : struct
        {
            TResult result = dismissResult;
            Window window = BuildDialogWindow(
                owner,
                messageBoxText,
                caption,
                icon,
                specs,
                defaultResult,
                dismissResult,
                rightToLeft,
                rightAlign,
                chosen => result = chosen);
            window.ShowDialog();
            return result;
        }

        internal static Window BuildDialogWindow<TResult>(
            Window owner,
            string messageBoxText,
            string caption,
            MessageBoxImage icon,
            DialogButtonSpec<TResult>[] specs,
            TResult defaultResult,
            TResult dismissResult,
            bool rightToLeft,
            bool rightAlign,
            Action<TResult> onResultSelected) where TResult : struct
        {
            owner ??= Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive);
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
                FlowDirection = rightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            };
            if (hasValidOwner) window.Owner = owner;
            window.SetResourceReference(Control.BackgroundProperty, SystemColors.ControlBrushKey);
            window.SetResourceReference(Control.ForegroundProperty, SystemColors.ControlTextBrushKey);
            CustomWindowChrome.ApplyCustomChrome(window);

            var text = new TextBlock
            {
                Text = messageBoxText ?? string.Empty,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = rightAlign ? TextAlignment.Right : TextAlignment.Left,
                MaxWidth = 600,
            };
            text.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.ControlTextBrushKey);

            var body = new DockPanel { Margin = new Thickness(20, 20, 24, 20), LastChildFill = true };
            if (GetIcon(icon) is { } iconSource)
            {
                var image = new Image { Source = iconSource, Width = 32, Height = 32, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Top };
                DockPanel.SetDock(image, Dock.Left);
                body.Children.Add(image);
            }
            body.Children.Add(text);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(12, 10, 12, 10) };
            var comparer = EqualityComparer<TResult>.Default;
            foreach (DialogButtonSpec<TResult> spec in specs)
            {
                var optionButton = new Button
                {
                    Content = spec.Label,
                    MinWidth = 88,
                    Padding = new Thickness(10, 3, 10, 3),
                    Margin = new Thickness(6, 0, 0, 0),
                    IsDefault = comparer.Equals(spec.Result, defaultResult),
                    IsCancel = comparer.Equals(spec.Result, dismissResult) && specs.Length > 1,
                };
                TResult chosen = spec.Result;
                optionButton.Click += (_, _) =>
                {
                    onResultSelected(chosen);
                    window.Close();
                };
                buttons.Children.Add(optionButton);
            }
            var buttonBar = new Border { Child = buttons, BorderThickness = new Thickness(0, 1, 0, 0) };
            buttonBar.SetResourceReference(Border.BackgroundProperty, SystemColors.ControlLightBrushKey);
            buttonBar.SetResourceReference(Border.BorderBrushProperty, SystemColors.ControlDarkBrushKey);
            DockPanel.SetDock(buttonBar, Dock.Bottom);

            var root = new DockPanel();
            root.Children.Add(buttonBar);
            root.Children.Add(body);
            window.Content = root;

            // Esc dismisses as the native box does (an OK-only box too), and Ctrl+C copies the message.
            window.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    onResultSelected(dismissResult);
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

            return window;
        }

        private static ImageSource GetIcon(MessageBoxImage icon)
        {
            if (icon == MessageBoxImage.None) return null;
            if (IconCache.TryGetValue(icon, out ImageSource cached)) return cached;

            System.Drawing.Icon systemIcon = icon switch
            {
                MessageBoxImage.Error => System.Drawing.SystemIcons.Error,
                MessageBoxImage.Warning => System.Drawing.SystemIcons.Warning,
                MessageBoxImage.Question => System.Drawing.SystemIcons.Question,
                MessageBoxImage.Information => System.Drawing.SystemIcons.Information,
                _ => null
            };
            if (systemIcon is null) return null;
            try
            {
                BitmapSource bitmap = Imaging.CreateBitmapSourceFromHIcon(systemIcon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                bitmap.Freeze();
                IconCache[icon] = bitmap;
                return bitmap;
            }
            catch
            {
                return null;
            }
        }
    }
}
