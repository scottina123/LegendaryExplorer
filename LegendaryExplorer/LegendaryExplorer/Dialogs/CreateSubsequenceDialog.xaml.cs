using System.Windows;
using System.Windows.Controls;
using LegendaryExplorer.Misc;

namespace LegendaryExplorer.Dialogs
{
    public partial class CreateSubsequenceDialog : NotifyPropertyChangedWindowBase
    {
        public string SequenceName => SequenceNameTextBox.Text?.Trim() ?? string.Empty;
        public string CustomLabel => CustomLabelTextBox.Text?.Trim() ?? string.Empty;

        public CreateSubsequenceDialog(string defaultName = "Sequence")
        {
            InitializeComponent();
            SequenceNameTextBox.Text = defaultName ?? "Sequence";
            UpdateCreateButtonState();

            Loaded += (_, _) =>
            {
                SequenceNameTextBox.Focus();
                SequenceNameTextBox.SelectAll();
            };
        }

        private void SequenceNameTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdateCreateButtonState();
        }

        private void UpdateCreateButtonState()
        {
            CreateButton.IsEnabled = !string.IsNullOrWhiteSpace(SequenceNameTextBox.Text);
        }

        private void CreateButton_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(SequenceName))
            {
                return;
            }

            DialogResult = true;
        }
    }
}
