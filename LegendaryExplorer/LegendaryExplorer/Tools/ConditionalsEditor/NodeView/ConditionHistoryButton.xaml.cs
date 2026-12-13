using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using FontAwesome5;

namespace LegendaryExplorer.Tools.ConditionalsEditor.NodeView
{
    /// <summary>
    /// Split undo/redo button styled for the Conditionals Editor Node View canvas toolbar.
    /// Clicking the main button applies 1 step; clicking the dropdown arrow lets the user undo/redo multiple steps at once.
    /// </summary>
    public partial class ConditionHistoryButton : UserControl
    {
        public static readonly DependencyProperty CommandProperty =
            DependencyProperty.Register(nameof(Command), typeof(ICommand), typeof(ConditionHistoryButton));

        public static readonly DependencyProperty DescriptionsProperty =
            DependencyProperty.Register(nameof(Descriptions), typeof(IEnumerable<string>), typeof(ConditionHistoryButton),
                new PropertyMetadata((sender, _) => ((ConditionHistoryButton)sender).Refresh()));

        public ICommand Command
        {
            get => (ICommand)GetValue(CommandProperty);
            set => SetValue(CommandProperty, value);
        }

        public IEnumerable<string> Descriptions
        {
            get => (IEnumerable<string>)GetValue(DescriptionsProperty);
            set => SetValue(DescriptionsProperty, value);
        }

        private bool _isRedo;
        public bool IsRedo
        {
            get => _isRedo;
            set
            {
                _isRedo = value;
                Refresh();
            }
        }

        private string Operation => IsRedo ? "Redo" : "Undo";

        public ConditionHistoryButton()
        {
            InitializeComponent();
            Refresh();
        }

        private void Refresh()
        {
            Arrow.IsChecked = false;
            Icon.Icon = IsRedo ? EFontAwesomeIcon.Solid_Redo : EFontAwesomeIcon.Solid_Undo;
            AutomationProperties.SetName(SingleStep, Operation);
            AutomationProperties.SetName(Arrow, $"{Operation} history");
            Arrow.ToolTip = $"{Operation} history";

            string next = Descriptions?.FirstOrDefault();
            IsEnabled = next != null;
            string shortcut = IsRedo ? "Ctrl+Y" : "Ctrl+Z";
            SingleStep.ToolTip = next == null
                ? $"{Operation} ({shortcut})"
                : $"{Operation} {next} ({shortcut})";
        }

        private void History_Opened(object sender, EventArgs e)
        {
            if (!IsEnabled || Descriptions == null)
            {
                return;
            }

            Arrow.IsHitTestVisible = false;
            Steps.ItemsSource = Descriptions
                .Select((description, index) => new HistoryStepItem(index + 1, description))
                .ToArray();
            Steps.SelectedIndex = 0;
            Steps.ScrollIntoView(Steps.SelectedItem);
            Steps.Focus();
        }

        private void History_Closed(object sender, EventArgs e)
        {
            Arrow.IsHitTestVisible = true;
            Steps.ItemsSource = null;
        }

        private void Steps_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            int count = Steps.SelectedIndex + 1;
            Summary.Text = count > 0
                ? $"{Operation} {count} {(count == 1 ? "step" : "steps")}"
                : string.Empty;
        }

        private void Steps_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (Steps.ContainerFromElement(e.OriginalSource as DependencyObject) is ListBoxItem row)
            {
                row.IsSelected = true;
            }
        }

        private void Steps_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (Steps.ContainerFromElement(e.OriginalSource as DependencyObject) is not ListBoxItem row)
            {
                return;
            }

            e.Handled = true;
            Apply(Steps.ItemContainerGenerator.IndexFromContainer(row) + 1);
        }

        private void Steps_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                Arrow.IsChecked = false;
            }
            else if (e.Key is Key.Enter or Key.Space)
            {
                Apply(Steps.SelectedIndex + 1);
            }
            else
            {
                return;
            }

            e.Handled = true;
        }

        internal void Apply(int count)
        {
            Arrow.IsChecked = false;
            if (count > 0 && Command?.CanExecute(count) == true)
            {
                Command.Execute(count);
            }
        }

        private sealed record HistoryStepItem(int Count, string Description);
    }

    /// <summary>
    /// Highlights all steps preceding the currently hovered/selected step in the undo/redo history list.
    /// </summary>
    public sealed class ConditionHistoryRangeConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
            values is [int count, int selectedIndex] && count <= selectedIndex;

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }
}
