using System;
using System.Windows;
using System.Windows.Controls;
using LegendaryExplorer.Audio;

namespace LegendaryExplorer.SharedUI
{
    /// <summary>
    /// Shared themed WPF controls for selecting speaker/line audio extraction output mode
    /// (individual WAV files, one unified WAV file, or sequential WAV files under 10 MB each).
    /// </summary>
    internal static class AudioExtractionOutputModeUI
    {
        internal sealed record OutputModeSelector(
            StackPanel Panel,
            RadioButton IndividualRadio,
            RadioButton UnifiedRadio,
            RadioButton SplitUnder10MBRadio,
            Func<AudioExtractionOutputMode> GetSelectedMode);

        internal static OutputModeSelector CreateSelector(
            AudioExtractionOutputMode initialMode,
            Action<AudioExtractionOutputMode> onModeChanged = null)
        {
            string groupName = $"AudioExtractionOutputMode_{Guid.NewGuid():N}";

            var header = new TextBlock
            {
                Text = "Output format:",
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(10, 4, 10, 4)
            };
            header.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.WindowTextBrushKey);

            RadioButton MakeRadio(string text, AudioExtractionOutputMode mode, string toolTip)
            {
                var label = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
                label.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.WindowTextBrushKey);
                var radio = new RadioButton
                {
                    GroupName = groupName,
                    Content = label,
                    IsChecked = initialMode == mode,
                    Margin = new Thickness(16, 0, 10, 5),
                    VerticalContentAlignment = VerticalAlignment.Top,
                    ToolTip = toolTip
                };
                radio.Checked += (_, _) => onModeChanged?.Invoke(mode);
                return radio;
            }

            var individualRadio = MakeRadio(
                "Individual WAV files (one per line)",
                AudioExtractionOutputMode.IndividualFiles,
                "Writes each extracted dialogue line as its own WAV file.");
            var unifiedRadio = MakeRadio(
                "Single unified WAV file (all clips combined sequentially)",
                AudioExtractionOutputMode.UnifiedFile,
                "Combines all extracted clips end-to-end into a single WAV file, playing one clip after another.");
            var splitRadio = MakeRadio(
                "Split WAV files (combined sequentially, under 10 MB each)",
                AudioExtractionOutputMode.SplitUnder10MB,
                "Combines clips end-to-end into sequential WAV files, starting a new part so every file stays under 10 MB.");

            AudioExtractionOutputMode GetSelectedMode()
            {
                if (unifiedRadio.IsChecked == true)
                {
                    return AudioExtractionOutputMode.UnifiedFile;
                }

                if (splitRadio.IsChecked == true)
                {
                    return AudioExtractionOutputMode.SplitUnder10MB;
                }

                return AudioExtractionOutputMode.IndividualFiles;
            }

            var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
            panel.Children.Add(header);
            panel.Children.Add(individualRadio);
            panel.Children.Add(unifiedRadio);
            panel.Children.Add(splitRadio);

            return new OutputModeSelector(panel, individualRadio, unifiedRadio, splitRadio, GetSelectedMode);
        }
    }
}
