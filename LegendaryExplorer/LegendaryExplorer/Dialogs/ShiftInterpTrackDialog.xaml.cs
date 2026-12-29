using System.Windows;
using LegendaryExplorer.SharedUI;
using MessageBox = LegendaryExplorer.SharedUI.ThemedMessageBox;

namespace LegendaryExplorer.Dialogs
{
    public class ShiftInterpTrackParameters
    {
        public float OffsetX { get; set; }
        public float OffsetY { get; set; }
        public float OffsetZ { get; set; }
        public float Roll { get; set; }
        public float Pitch { get; set; }
        public float Yaw { get; set; }
        public float TimeOffset { get; set; }
        public bool IncludeAnchorObjectMoves { get; set; }

        public ShiftInterpTrackParameters()
        {
            OffsetX = 0;
            OffsetY = 0;
            OffsetZ = 0;
            Roll = 0;
            Pitch = 0;
            Yaw = 0;
            TimeOffset = 0;
            IncludeAnchorObjectMoves = false;
        }
    }

    public partial class ShiftInterpTrackDialog : Window
    {
        public ShiftInterpTrackParameters Parameters { get; private set; }

        public ShiftInterpTrackDialog() : this(true, true, "Shift Interp Track Parameters")
        {
        }

        public ShiftInterpTrackDialog(bool includeTimeOffset, bool includeAnchorObjectMoves, string title, bool includeSpatialOffsets = true)
            : this(includeTimeOffset, includeAnchorObjectMoves, title, includePositionOffsets: includeSpatialOffsets, includeRotationOffsets: includeSpatialOffsets)
        {
        }

        public ShiftInterpTrackDialog(bool includeTimeOffset, bool includeAnchorObjectMoves, string title, bool includePositionOffsets, bool includeRotationOffsets)
        {
            Parameters = new ShiftInterpTrackParameters();
            InitializeComponent();
            CustomWindowChrome.ApplyCustomChrome(this);
            Title = title;
            if (FindName("PositionOffsetGroupBox") is FrameworkElement positionOffsetGroupBox)
            {
                positionOffsetGroupBox.Visibility = includePositionOffsets ? Visibility.Visible : Visibility.Collapsed;
            }
            if (FindName("RotationOffsetGroupBox") is FrameworkElement rotationOffsetGroupBox)
            {
                rotationOffsetGroupBox.Visibility = includeRotationOffsets ? Visibility.Visible : Visibility.Collapsed;
            }
            if (FindName("TimeOffsetGroupBox") is FrameworkElement timeOffsetGroupBox)
            {
                timeOffsetGroupBox.Visibility = includeTimeOffset ? Visibility.Visible : Visibility.Collapsed;
            }
            IncludeAnchorCheckBox.Visibility = includeAnchorObjectMoves ? Visibility.Visible : Visibility.Collapsed;
        }

        private void OkButton_Click(object sender, RoutedEventArgs e)
        {
            if (!TryParseFiniteFloat(OffsetXTextBox.Text, out var offsetX) ||
                !TryParseFiniteFloat(OffsetYTextBox.Text, out var offsetY) ||
                !TryParseFiniteFloat(OffsetZTextBox.Text, out var offsetZ) ||
                !TryParseFiniteFloat(RollTextBox.Text, out var roll) ||
                !TryParseFiniteFloat(PitchTextBox.Text, out var pitch) ||
                !TryParseFiniteFloat(YawTextBox.Text, out var yaw) ||
                !TryParseFiniteFloat(TimeOffsetTextBox.Text, out var timeOffset))
            {
                MessageBox.Show("All fields must contain valid finite numbers.", "Invalid Input", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            Parameters.OffsetX = offsetX;
            Parameters.OffsetY = offsetY;
            Parameters.OffsetZ = offsetZ;
            Parameters.Roll = roll;
            Parameters.Pitch = pitch;
            Parameters.Yaw = yaw;
            Parameters.TimeOffset = timeOffset;
            Parameters.IncludeAnchorObjectMoves = IncludeAnchorCheckBox.IsChecked == true;

            DialogResult = true;
            Close();
        }

        private static bool TryParseFiniteFloat(string text, out float value) =>
            float.TryParse(text, out value) && float.IsFinite(value);

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}
