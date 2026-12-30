using System.Windows;
using System.Windows.Input;
using LegendaryExplorer.Misc;
using LegendaryExplorerCore.Kismet;
using LegendaryExplorerCore.Packages;

namespace LegendaryExplorer.Dialogs
{
    public partial class SequenceLabelDialog : NotifyPropertyChangedWindowBase
    {
        public string EnteredLabel { get; private set; }

        public SequenceLabelDialog(MEGame game, SequenceLabelInfo labelInfo)
        {
            InitializeComponent();

            SequenceNameTextBlock.Text = labelInfo.SequenceDisplayName;
            GameBadgeTextBlock.Text = game.ToString();
            DefaultSummaryTextBlock.Text = labelInfo.HasDefaultSummary
                ? labelInfo.DefaultSummary
                : "None (custom / DLC mod sequence)";

            CustomLabelTextBox.Text = labelInfo.UserLabel ?? string.Empty;
            ResetButton.IsEnabled = labelInfo.HasUserLabel;
            ResetButton.Content = labelInfo.HasDefaultSummary ? "Reset to Default" : "Clear Custom Label";

            Loaded += (_, _) =>
            {
                CustomLabelTextBox.Focus();
                CustomLabelTextBox.SelectAll();
            };
        }

        private void SaveButton_Click(object sender, RoutedEventArgs e)
        {
            EnteredLabel = CustomLabelTextBox.Text?.Trim() ?? string.Empty;
            DialogResult = true;
        }

        private void ResetButton_Click(object sender, RoutedEventArgs e)
        {
            EnteredLabel = string.Empty;
            DialogResult = true;
        }

        private void CustomLabelTextBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                SaveButton_Click(sender, e);
                e.Handled = true;
            }
        }
    }
}
