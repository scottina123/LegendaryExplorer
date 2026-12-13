using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LegendaryExplorer.Misc;

namespace LegendaryExplorer.Dialogs
{
    /// <summary>
    /// Represents a selectable option in <see cref="ChoiceDialog"/> with a primary label and optional description.
    /// </summary>
    public class ChoiceOption
    {
        public object Value { get; }
        public string Label { get; }
        public string Description { get; }
        public string ToolTip { get; }
        public bool IsDefault { get; }
        public bool IsEnabled { get; }
        public bool HasDescription => !string.IsNullOrWhiteSpace(Description);

        public ChoiceOption(
            object value,
            string label,
            string description = null,
            bool isDefault = false,
            bool isEnabled = true,
            string toolTip = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(label);
            Value = value;
            Label = label;
            Description = string.IsNullOrWhiteSpace(description) ? null : description;
            IsDefault = isDefault;
            IsEnabled = isEnabled;
            ToolTip = string.IsNullOrWhiteSpace(toolTip) ? null : toolTip;
        }
    }

    /// <summary>
    /// A strongly typed selectable option for <see cref="ChoiceDialog"/>.
    /// </summary>
    public sealed class ChoiceOption<T> : ChoiceOption
    {
        public new T Value { get; }

        public ChoiceOption(
            T value,
            string label,
            string description = null,
            bool isDefault = false,
            bool isEnabled = true,
            string toolTip = null)
            : base(value, label, description, isDefault, isEnabled, toolTip)
        {
            Value = value;
        }
    }

    /// <summary>
    /// Reusable modal dialog for letting the user pick one of multiple custom-labeled options
    /// instead of overloading <see cref="MessageBoxButton.YesNoCancel"/>.
    /// </summary>
    public partial class ChoiceDialog : NotifyPropertyChangedWindowBase
    {
        public sealed class OptionItem
        {
            public ChoiceOption Option { get; }
            public int Index { get; }
            public bool IsEffectiveDefault { get; }

            internal OptionItem(ChoiceOption option, int index, bool isEffectiveDefault)
            {
                Option = option;
                Index = index;
                IsEffectiveDefault = isEffectiveDefault;
            }
        }

        public string Heading { get; }
        public bool HasHeading => !string.IsNullOrWhiteSpace(Heading);

        public string Message { get; }
        public bool HasMessage => !string.IsNullOrWhiteSpace(Message);

        public string Details { get; }
        public bool HasDetails => !string.IsNullOrWhiteSpace(Details);

        public string OptionsHeading { get; }
        public bool HasOptionsHeading => !string.IsNullOrWhiteSpace(OptionsHeading);

        public ImageSource DialogIcon { get; }
        public bool HasIcon => DialogIcon is not null;

        public string CancelText { get; }
        public bool ShowCancelButton => !string.IsNullOrWhiteSpace(CancelText);

        public IReadOnlyList<ChoiceOption> Options { get; }
        public IReadOnlyList<OptionItem> OptionItems { get; }

        public ChoiceOption SelectedOption { get; private set; }
        public object SelectedValue => SelectedOption?.Value;
        public int SelectedIndex { get; private set; } = -1;

        public ChoiceDialog(
            Control owner,
            string title,
            string message,
            IEnumerable<ChoiceOption> options,
            string heading = null,
            string details = null,
            string optionsHeading = null,
            string cancelText = "Cancel",
            MessageBoxImage icon = MessageBoxImage.None,
            double width = 540)
        {
            ArgumentNullException.ThrowIfNull(options);

            var optionList = new List<ChoiceOption>();
            foreach (ChoiceOption option in options)
            {
                ArgumentNullException.ThrowIfNull(option, nameof(options));
                optionList.Add(option);
            }

            if (optionList.Count == 0)
            {
                throw new ArgumentException("At least one option is required.", nameof(options));
            }

            Heading = string.IsNullOrWhiteSpace(heading) ? null : heading;
            Message = string.IsNullOrWhiteSpace(message) ? null : message;
            Details = string.IsNullOrWhiteSpace(details) ? null : details;
            OptionsHeading = string.IsNullOrWhiteSpace(optionsHeading) ? null : optionsHeading;
            CancelText = string.IsNullOrWhiteSpace(cancelText) ? null : cancelText;
            DialogIcon = GetIcon(icon);
            Options = optionList;

            bool assignedDefault = false;
            var items = new List<OptionItem>(optionList.Count);
            for (int i = 0; i < optionList.Count; i++)
            {
                ChoiceOption option = optionList[i];
                bool isDefault = !assignedDefault && option.IsEnabled && option.IsDefault;
                if (isDefault) assignedDefault = true;
                items.Add(new OptionItem(option, i, isDefault));
            }
            OptionItems = items;

            DataContext = this;
            InitializeComponent();
            Title = title ?? string.Empty;
            if (!double.IsNaN(width) && width >= MinWidth)
            {
                Width = width;
            }

            AttachOwner(owner);
            PreviewKeyDown += ChoiceDialog_PreviewKeyDown;
            Loaded += ChoiceDialog_Loaded;
        }

        /// <summary>
        /// Shows a modal choice dialog with strongly typed options and sets <paramref name="selectedValue"/> when the user picks one.
        /// Returns <see langword="false"/> if the dialog is cancelled or closed.
        /// </summary>
        public static bool TryShow<T>(
            Control owner,
            string title,
            string message,
            IEnumerable<ChoiceOption<T>> options,
            out T selectedValue,
            string heading = null,
            string details = null,
            string optionsHeading = null,
            string cancelText = "Cancel",
            MessageBoxImage icon = MessageBoxImage.None,
            double width = 540)
        {
            ChoiceOption<T> chosen = Show(owner, title, message, options, heading, details, optionsHeading, cancelText, icon, width);
            if (chosen is not null)
            {
                selectedValue = chosen.Value;
                return true;
            }

            selectedValue = default;
            return false;
        }

        /// <summary>
        /// Shows a modal choice dialog with strongly typed options and returns the chosen option, or <see langword="null"/> if cancelled.
        /// </summary>
        public static ChoiceOption<T> Show<T>(
            Control owner,
            string title,
            string message,
            IEnumerable<ChoiceOption<T>> options,
            string heading = null,
            string details = null,
            string optionsHeading = null,
            string cancelText = "Cancel",
            MessageBoxImage icon = MessageBoxImage.None,
            double width = 540)
        {
            return Show(owner, title, message, (IEnumerable<ChoiceOption>)options, heading, details, optionsHeading, cancelText, icon, width)
                as ChoiceOption<T>;
        }

        /// <summary>
        /// Shows a modal choice dialog with string option labels and returns the chosen label, or <see langword="null"/> if cancelled.
        /// </summary>
        public static string Show(
            Control owner,
            string title,
            string message,
            IEnumerable<string> options,
            string heading = null,
            string details = null,
            string optionsHeading = null,
            string defaultOption = null,
            string cancelText = "Cancel",
            MessageBoxImage icon = MessageBoxImage.None,
            double width = 540)
        {
            ArgumentNullException.ThrowIfNull(options);
            var choiceOptions = options.Select(label =>
                new ChoiceOption<string>(label, label, isDefault: defaultOption is not null && string.Equals(label, defaultOption, StringComparison.Ordinal)));
            return Show(owner, title, message, choiceOptions, heading, details, optionsHeading, cancelText, icon, width)?.Value;
        }

        /// <summary>
        /// Shows a modal choice dialog and returns the chosen <see cref="ChoiceOption"/>, or <see langword="null"/> if cancelled.
        /// </summary>
        public static ChoiceOption Show(
            Control owner,
            string title,
            string message,
            IEnumerable<ChoiceOption> options,
            string heading = null,
            string details = null,
            string optionsHeading = null,
            string cancelText = "Cancel",
            MessageBoxImage icon = MessageBoxImage.None,
            double width = 540)
        {
            if (Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
            {
                return dispatcher.Invoke(() =>
                    Show(owner, title, message, options, heading, details, optionsHeading, cancelText, icon, width));
            }

            Control resolvedOwner = owner ?? Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive);
            var dialog = new ChoiceDialog(resolvedOwner, title, message, options, heading, details, optionsHeading, cancelText, icon, width);
            return dialog.ShowDialog() == true ? dialog.SelectedOption : null;
        }

        private void AttachOwner(Control owner)
        {
            Window ownerWindow = owner as Window ?? (owner is not null ? GetWindow(owner) : null);
            if (ownerWindow is { IsLoaded: true } && PresentationSource.FromVisual(ownerWindow) != null && !ReferenceEquals(ownerWindow, this))
            {
                Owner = ownerWindow;
                WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            else
            {
                WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }
        }

        private void ChoiceDialog_Loaded(object sender, RoutedEventArgs e)
        {
            OptionItem defaultItem = OptionItems.FirstOrDefault(item => item.IsEffectiveDefault);
            if (defaultItem is not null && FindOptionButton(defaultItem) is { } defaultButton)
            {
                defaultButton.Focus();
            }
            else if (ShowCancelButton)
            {
                CancelButton.Focus();
            }
        }

        private Button FindOptionButton(OptionItem item)
        {
            OptionsItemsControl.ApplyTemplate();
            if (OptionsItemsControl.ItemContainerGenerator.ContainerFromItem(item) is not DependencyObject container)
            {
                return null;
            }

            return FindVisualChild<Button>(container);
        }

        private static T FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
        {
            int count = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(parent, i);
                if (child is T match)
                {
                    return match;
                }

                if (FindVisualChild<T>(child) is { } nested)
                {
                    return nested;
                }
            }

            return null;
        }

        private void OptionButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: OptionItem item } || !item.Option.IsEnabled)
            {
                return;
            }

            SelectedOption = item.Option;
            SelectedIndex = item.Index;
            DialogResult = true;
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            SelectedOption = null;
            SelectedIndex = -1;
            Close();
        }

        private void DetailsBox_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (DetailsScrollViewer.ScrollableHeight <= 0)
            {
                return;
            }

            DetailsScrollViewer.ScrollToVerticalOffset(DetailsScrollViewer.VerticalOffset - e.Delta / 3.0);
            e.Handled = true;
        }

        private void ChoiceDialog_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && ShowCancelButton)
            {
                SelectedOption = null;
                SelectedIndex = -1;
                Close();
                e.Handled = true;
            }
            else if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control)
            {
                if (Keyboard.FocusedElement is TextBox { SelectionLength: > 0 })
                {
                    return;
                }

                try
                {
                    Clipboard.SetText(BuildClipboardText());
                    e.Handled = true;
                }
                catch
                {
                    // Clipboard busy
                }
            }
        }

        internal string BuildClipboardText()
        {
            var sb = new StringBuilder();
            if (!string.IsNullOrWhiteSpace(Title)) sb.AppendLine(Title);
            if (HasHeading)
            {
                if (sb.Length > 0) sb.AppendLine();
                sb.AppendLine(Heading);
            }
            if (HasMessage)
            {
                if (sb.Length > 0) sb.AppendLine();
                sb.AppendLine(Message);
            }
            if (HasDetails)
            {
                if (sb.Length > 0) sb.AppendLine();
                sb.AppendLine(Details);
            }
            if (HasOptionsHeading)
            {
                if (sb.Length > 0) sb.AppendLine();
                sb.AppendLine(OptionsHeading);
            }
            if (Options.Count > 0)
            {
                if (sb.Length > 0) sb.AppendLine();
                foreach (ChoiceOption option in Options)
                {
                    sb.Append("- ").AppendLine(option.Label);
                    if (option.HasDescription)
                    {
                        sb.Append("  ").AppendLine(option.Description);
                    }
                }
            }

            return sb.ToString().TrimEnd();
        }

        private static ImageSource GetIcon(MessageBoxImage icon)
        {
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
                return Imaging.CreateBitmapSourceFromHIcon(systemIcon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            }
            catch
            {
                return null;
            }
        }
    }
}
